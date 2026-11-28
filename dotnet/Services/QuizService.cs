using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Backend.Services;

/// <summary>
/// Service pour gérer les Quiz
/// </summary>
public class QuizService : IQuizService
{
    private readonly ApplicationDbContext _context;
    private readonly IFastApiClient _fastApiClient;
    private readonly ILogger<QuizService> _logger;
    private readonly INtfyService _ntfy;
    private readonly IBadgeService _badges;
    private const double PASSING_SCORE = 50.0;

    // ParsePlayQuestions et SubmitQuizAttemptAsync lisent QuestionsJson avec des
    // clés minuscules ("id", "question", "correctAnswer"...), le même format que
    // renvoie Python. JsonSerializer.Serialize(objet) sans cette policy produit
    // des clés PascalCase ("Id", "Question"...) que JsonElement.GetProperty ne
    // retrouve jamais (recherche sensible à la casse)  le quiz s'enregistrait
    // sans erreur mais s'affichait vide côté élève (questions/options blanches).
    private static readonly JsonSerializerOptions CamelCaseJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public QuizService(ApplicationDbContext context, IFastApiClient fastApiClient, ILogger<QuizService> logger, INtfyService ntfy, IBadgeService badges)
    {
        _context = context;
        _fastApiClient = fastApiClient;
        _logger = logger;
        _ntfy = ntfy;
        _badges = badges;
    }

    /// <summary>
    /// Audit des accès du 28/11/2026 : les routes anonymes de liste et de
    /// lecture servaient aussi les quiz tirés d'une épreuve payante (ExamId)
    /// et les quiz personnels générés par WinAI pour un élève. Le catalogue
    /// public se limite aux quiz publiés, hors épreuve et hors génération IA.
    /// </summary>
    public static readonly System.Linq.Expressions.Expression<Func<Quiz, bool>> PublicCatalog =
        q => q.IsPublished && q.ExamId == null && !q.IsAIGenerated;
    private static readonly Func<Quiz, bool> IsPublicCatalog = PublicCatalog.Compile();

    public async Task<QuizDto?> GetQuizByIdAsync(int id, int? viewerUserId = null)
    {
        var quiz = await _context.Quizzes
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.Id == id && !q.IsDeleted);
        // Sans compte : catalogue public seulement.
        if (quiz != null && viewerUserId == null && !IsPublicCatalog(quiz)) quiz = null;

        return quiz != null ? MapToDto(quiz) : null;
    }

    public async Task<IEnumerable<QuizDto>> GetAllQuizzesAsync(int page = 1, int pageSize = 20)
    {
        var quizzes = await _context.Quizzes
            .AsNoTracking()
            .Where(q => !q.IsDeleted)
            .Where(PublicCatalog)
            .OrderByDescending(q => q.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return quizzes.Select(MapToDto);
    }

    public async Task<IEnumerable<QuizDto>> GetQuizzesAsync(QuizSearchFilterDto filter)
    {
        var query = _context.Quizzes
            .AsNoTracking()
            .Where(q => !q.IsDeleted)
            .Where(PublicCatalog);

        // Filtres
        if (!string.IsNullOrEmpty(filter.Subject))
            query = query.Where(q => q.Subject == filter.Subject);

        if (filter.Difficulty.HasValue)
            query = query.Where(q => q.Difficulty == filter.Difficulty.ToString());

        if (filter.MinDuration.HasValue)
            query = query.Where(q => q.TimeLimit >= filter.MinDuration);

        if (filter.MaxDuration.HasValue)
            query = query.Where(q => q.TimeLimit <= filter.MaxDuration);

        if (filter.OnlyPublished.HasValue && filter.OnlyPublished.Value)
            query = query.Where(q => q.IsPublished);

        if (!string.IsNullOrEmpty(filter.SearchTerm))
            query = query.Where(q => q.Title.Contains(filter.SearchTerm) ||
                                     q.Description != null && q.Description.Contains(filter.SearchTerm));

        // Tri
        query = (filter.SortBy?.ToLower()) switch
        {
            "title" => filter.SortOrder == "asc" ? query.OrderBy(q => q.Title) : query.OrderByDescending(q => q.Title),
            "difficulty" => filter.SortOrder == "asc" ? query.OrderBy(q => q.Difficulty) : query.OrderByDescending(q => q.Difficulty),
            "duration" => filter.SortOrder == "asc" ? query.OrderBy(q => q.TimeLimit) : query.OrderByDescending(q => q.TimeLimit),
            _ => query.OrderByDescending(q => q.CreatedAt),
        };

        var quizzes = await query
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync();

        return quizzes.Select(MapToDto);
    }

    public async Task<IEnumerable<QuizDto>> GetQuizzesBySubjectAsync(string subject, int page = 1, int pageSize = 20)
    {
        var quizzes = await _context.Quizzes
            .AsNoTracking()
            .Where(q => q.Subject == subject && !q.IsDeleted)
            .Where(PublicCatalog)
            .OrderByDescending(q => q.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return quizzes.Select(MapToDto);
    }

    public async Task<IEnumerable<QuizDto>> GetQuizzesByDifficultyAsync(string difficulty, int page = 1, int pageSize = 20)
    {
        var quizzes = await _context.Quizzes
            .AsNoTracking()
            .Where(q => q.Difficulty == difficulty && !q.IsDeleted)
            .Where(PublicCatalog)
            .OrderByDescending(q => q.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return quizzes.Select(MapToDto);
    }

    public async Task<IEnumerable<QuizDto>> SearchQuizzesAsync(string searchTerm, int page = 1, int pageSize = 20)
    {
        var quizzes = await _context.Quizzes
            .AsNoTracking()
            .Where(q => !q.IsDeleted &&
                       (q.Title.Contains(searchTerm) ||
                        q.Description != null && q.Description.Contains(searchTerm) ||
                        q.Subject.Contains(searchTerm)))
            .Where(PublicCatalog)
            .OrderByDescending(q => q.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return quizzes.Select(MapToDto);
    }

    public async Task<IEnumerable<QuizDto>> GetPublishedQuizzesAsync(int page = 1, int pageSize = 20, int? viewerUserId = null)
    {
        var quizzes = await _context.Quizzes
            .AsNoTracking()
            .Where(q => q.IsPublished && !q.IsDeleted && (!q.IsAIGenerated || q.CreatedByUserId == viewerUserId))
            .OrderByDescending(q => q.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return quizzes.Select(MapToDto);
    }

    public async Task<QuizResultResponseDto> SubmitQuizAttemptAsync(int quizId, int userId, SubmitQuizAttemptRequestDto request)
    {
        // Charger le quiz avec les questions
        var quiz = await _context.Quizzes
            .FirstOrDefaultAsync(q => q.Id == quizId && !q.IsDeleted);

        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {quizId} not found");

        // Décision du 2026-10-26 : examen de formation en pause 24 h après 3 échecs consécutifs.
        var courseExam = await CourseExamRetakePolicy.FindAsync(_context, quizId);
        if (courseExam != null)
        {
            var retake = await CourseExamRetakePolicy.StatusAsync(_context, userId, quizId, courseExam.PassScore, DateTime.UtcNow);
            if (retake.Locked) throw new CourseExamPausedException(retake.LockedUntil!.Value, courseExam.CourseId);
        }

        // Une seule tentative pour un quiz généré par WinAI pour SOI  les
        // réponses/corrections sont visibles dès la première fois, le
        // rejouer ne testerait plus rien. Les quiz admin (IsAIGenerated
        // false) restent librement rejouables, décision explicite du
        // chantier : ce blocage ne doit viser QUE le contenu généré par IA
        // pour cet élève précis, jamais un quiz partagé/attribué.
        if (quiz.IsAIGenerated && quiz.CreatedByUserId == userId)
        {
            var alreadyAttempted = await _context.QuizAttempts.AnyAsync(a => a.UserId == userId && a.QuizId == quizId);
            if (alreadyAttempted)
                throw new InvalidOperationException("Tu as déjà répondu à ce quiz généré par WinAI. Génère-en un nouveau.");
        }

        // Module 11 : quiz répondu dans le cadre d'une assignation de classe.
        Assignment? assignment = null;
        if (request.AssignmentId.HasValue)
        {
            assignment = await _context.Assignments.Include(a => a.TeacherClass)
                .FirstOrDefaultAsync(a => a.Id == request.AssignmentId.Value)
                ?? throw new KeyNotFoundException("Devoir introuvable.");
            if (assignment.QuizId != quizId)
                throw new InvalidOperationException("Ce devoir ne correspond pas à ce quiz.");
            var isMember = await _context.TeacherClassStudents
                .AnyAsync(cs => cs.TeacherClassId == assignment.TeacherClassId && cs.StudentId == userId);
            if (!isMember)
                throw new InvalidOperationException("Tu n'es pas dans la classe concernée par ce devoir.");
            var alreadySubmitted = await _context.Submissions
                .AnyAsync(s => s.AssignmentId == assignment.Id && s.StudentId == userId);
            if (alreadySubmitted)
                throw new InvalidOperationException("Tu as déjà répondu à ce quiz/épreuve.");
        }

        // Parser les questions depuis JSON
        var questionsJson = JsonDocument.Parse(quiz.QuestionsJson);
        var questions = questionsJson.RootElement.EnumerateArray().ToList();

        if (questions.Count == 0)
            throw new InvalidOperationException("Quiz has no questions");

        // Évaluer les réponses. Module 9 : une question peut porter
        // "type": "open" (réponse libre)  elle n'est jamais auto-corrigée
        // par comparaison exacte de chaîne et attend la validation du
        // professeur, au même titre qu'une copie de devoir. Absence du champ
        // "type" = "mcq" (comportement historique inchangé).
        int correctAnswers = 0;
        int mcqCount = 0;
        var questionResults = new List<QuizQuestionResultDto>();
        var openGrading = new List<Dictionary<string, object?>>();

        for (int i = 0; i < questions.Count; i++)
        {
            var question = questions[i];
            var questionId = question.GetProperty("id").GetString();
            var questionType = question.TryGetProperty("type", out var tEl) ? (tEl.GetString() ?? "mcq") : "mcq";
            var userAnswer = request.Answers.FirstOrDefault(a => a.QuestionId == questionId)?.Answer ?? "";
            var points = question.TryGetProperty("points", out var pts) ? pts.GetInt32() : 1;

            if (questionType == "open")
            {
                openGrading.Add(new Dictionary<string, object?>
                {
                    ["questionId"] = questionId,
                    ["label"] = question.TryGetProperty("question", out var qLabel) ? qLabel.GetString() : questionId,
                    ["studentAnswer"] = userAnswer,
                    ["maxPoints"] = points,
                    ["score"] = (double?)null,
                    ["confidence"] = (double?)null,
                    ["note"] = "",
                    ["graded"] = false,
                });
                questionResults.Add(new QuizQuestionResultDto
                {
                    QuestionId = questionId,
                    UserAnswer = userAnswer,
                    CorrectAnswer = question.TryGetProperty("correctAnswer", out var ca) ? (ca.GetString() ?? "") : "",
                    IsCorrect = false,
                    Explanation = question.TryGetProperty("explanation", out var exp1) ? exp1.GetString() : null,
                    Points = points,
                    NeedsReview = true,
                });
                continue;
            }

            mcqCount++;
            var correctAnswer = question.GetProperty("correctAnswer").GetString();
            var isCorrect = userAnswer.Equals(correctAnswer, StringComparison.OrdinalIgnoreCase);

            if (isCorrect)
                correctAnswers++;

            questionResults.Add(new QuizQuestionResultDto
            {
                QuestionId = questionId,
                UserAnswer = userAnswer,
                CorrectAnswer = correctAnswer,
                IsCorrect = isCorrect,
                Explanation = question.TryGetProperty("explanation", out var exp)
                    ? exp.GetString()
                    : null,
                Points = points,
                NeedsReview = false,
            });
        }

        var hasOpenQuestions = openGrading.Count > 0;
        // Score provisoire basé uniquement sur les questions à choix multiples
        // tant que les questions ouvertes n'ont pas été validées par le
        // professeur (cas limite explicite du Module 9 : ne jamais inventer
        // une note sur la part non corrigée).
        decimal score = mcqCount > 0 ? (correctAnswers / (decimal)mcqCount) * 100 : 0;
        int timeSpentSeconds = request.TimeSpentSeconds;

        // Sauvegarder la tentative
        var attempt = new QuizAttempt
        {
            QuizId = quizId,
            UserId = userId,
            AssignmentId = assignment?.Id,
            UserAnswersJson = JsonSerializer.Serialize(request.Answers),
            Score = score,
            // Calculé mais jamais enregistré avant le 27/11/2026 : le parent voyait « 0/10 » à côté de 50 %.
            CorrectAnswers = correctAnswers,
            TimeSpentSeconds = timeSpentSeconds,
            CompletedAt = DateTime.UtcNow,
            Passed = score >= (decimal)PASSING_SCORE,
            Status = hasOpenQuestions ? "PendingReview" : "Submitted",
            OpenGradingJson = hasOpenQuestions ? JsonSerializer.Serialize(openGrading) : null,
        };

        _context.QuizAttempts.Add(attempt);

        // Incrémenter les statistiques du quiz (sur le score provisoire,
        // comme pour un quiz catalogue classique).
        quiz.Attempts++;
        if (score >= (decimal)PASSING_SCORE)
            quiz.PassingAttempts++;
        quiz.TotalScore += (decimal)score;

        _context.Quizzes.Update(quiz);
        await _context.SaveChangesAsync();

        // Module 24 (lot 8, rattrapage 16.2) : déblocage des badges "quiz"
        // (premier quiz réussi, 10 quiz réussis, score parfait) au moment de
        // l'action concernée — la série de jours actifs est, elle, rattrapée
        // en tâche de fond (BadgeBacklogUnlockService), car son calcul lit
        // plusieurs tables indépendamment de ce flux.
        if (attempt.Passed || score == 100m)
        {
            try { await _badges.EvaluateForUserAsync(userId); }
            catch (Exception ex) { _logger.LogWarning(ex, "Badge evaluation failed after quiz attempt {AttemptId}", attempt.Id); }
        }

        // Module 11 : pont vers la file de correction des devoirs, pour que
        // l'élève comme le professeur retrouvent cette réponse au même
        // endroit qu'un devoir classique (aucun écran parallèle).
        if (assignment != null)
        {
            var scaledScore = assignment.MaxScore > 0 ? Math.Round(score / 100m * assignment.MaxScore, 2) : score;
            var openSummary = hasOpenQuestions
                ? string.Join("\n\n", openGrading.Select(g => $"Q: {g["label"]}\nRéponse : {g["studentAnswer"]}"))
                : null;
            var submission = new Submission
            {
                AssignmentId = assignment.Id,
                StudentId = userId,
                Content = openSummary,
                Source = "student",
                QuizAttemptId = attempt.Id,
                SubmittedAt = attempt.CompletedAt,
                Status = hasOpenQuestions ? "pending" : "corrected",
                Score = hasOpenQuestions ? null : scaledScore,
                Comment = hasOpenQuestions ? null : $"Corrigé automatiquement : {correctAnswers}/{mcqCount} bonnes réponses.",
                GradedAt = hasOpenQuestions ? null : DateTime.UtcNow,
            };
            _context.Submissions.Add(submission);
            await _context.SaveChangesAsync();

            // Module 10 : notifier le professeur s'il reste des questions
            // ouvertes à valider (comme une soumission de devoir classique) ;
            // sinon, notifier directement l'élève puisque la correction est
            // déjà entièrement automatique.
            try
            {
                var student = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
                if (hasOpenQuestions)
                {
                    // Lot 10.6 : dans la langue du destinataire (User.Locale).
                    await _ntfy.PublishLocalizedAsync(_context,
                        $"winplus-user-{assignment.TeacherId}",
                        new("Nouvelle copie à corriger", "New work to mark"),
                        new($"{(student == null ? "Un élève" : $"{student.FirstName} {student.LastName}".Trim())} a répondu à « {assignment.Title} » (questions ouvertes à valider).",
                            $"{(student == null ? "A student" : $"{student.FirstName} {student.LastName}".Trim())} has answered \"{assignment.Title}\" (open questions to review)."),
                        userId: assignment.TeacherId, type: "Submission",
                        relatedEntityType: "Submission", relatedEntityId: submission.Id);
                }
                else
                {
                    await _ntfy.PublishLocalizedAsync(_context,
                        $"winplus-user-{userId}",
                        new("Quiz corrigé", "Quiz marked"),
                        new($"Ta réponse à « {assignment.Title} » a été corrigée automatiquement : {scaledScore}/{assignment.MaxScore}.",
                            $"Your answer to \"{assignment.Title}\" has been marked automatically: {scaledScore}/{assignment.MaxScore}."),
                        userId: userId, type: "Submission",
                        relatedEntityType: "Submission", relatedEntityId: submission.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Notification de la réponse au quiz assigné {AssignmentId} échouée", assignment.Id);
            }
        }

        // Retourner la réponse avec résultats
        return new QuizResultResponseDto
        {
            AttemptId = attempt.Id,
            Score = (double)score,
            Passed = attempt.Passed,
            TotalQuestions = questions.Count,
            CorrectAnswers = correctAnswers,
            TimeSpentSeconds = timeSpentSeconds,
            CompletedAt = attempt.CompletedAt,
            QuestionResults = questionResults,
            PendingHumanReview = hasOpenQuestions,
        };
    }

    public async Task<QuizAttemptDto?> GetQuizAttemptAsync(int attemptId)
    {
        var attempt = await _context.QuizAttempts
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == attemptId);

        return attempt != null ? MapAttemptToDto(attempt) : null;
    }

    public async Task<IEnumerable<QuizAttemptDto>> GetUserQuizAttemptsAsync(int userId, int quizId)
    {
        // !a.Quiz.IsDeleted explicite : sans référence à la navigation Quiz
        // dans cette requête, le filtre global d'EF sur Quiz (!IsDeleted) ne
        // s'applique pas  "Vider l'historique" (hard-delete des quiz
        // masqués) laissait sinon leurs tentatives visibles ici.
        var attempts = await _context.QuizAttempts
            .AsNoTracking()
            .Where(a => a.UserId == userId && a.QuizId == quizId && !a.Quiz!.IsDeleted)
            .OrderByDescending(a => a.CompletedAt)
            .ToListAsync();

        return attempts.Select(MapAttemptToDto);
    }

    public async Task<IEnumerable<QuizAttemptDto>> GetUserAllQuizAttemptsAsync(int userId, int page = 1, int pageSize = 20)
    {
        var attempts = await _context.QuizAttempts
            .AsNoTracking()
            .Where(a => a.UserId == userId && !a.Quiz!.IsDeleted)
            .OrderByDescending(a => a.CompletedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return attempts.Select(MapAttemptToDto);
    }

    public async Task<QuizDto> CreateQuizAsync(CreateQuizRequestDto request)
    {
        var difficultyMap = new Dictionary<int, string> 
        { 
            { 1, "easy" }, 
            { 2, "medium" }, 
            { 3, "hard" } 
        };
        
        var quiz = new Quiz
        {
            Title = request.Title,
            Description = request.Description,
            SubjectId = request.SubjectId,
            ExamId = request.ExamId,
            Subject = request.Subject,
            QuestionsJson = JsonSerializer.Serialize(request.Questions, CamelCaseJson),
            Difficulty = difficultyMap.ContainsKey(request.Difficulty) ? difficultyMap[request.Difficulty] : "medium",
            TimeLimit = request.DurationMinutes,
            IsPublished = false,
            CreatedAt = DateTime.UtcNow,
        };

        _context.Quizzes.Add(quiz);
        await _context.SaveChangesAsync();

        return MapToDto(quiz);
    }

    public async Task<QuizDto> UpdateQuizAsync(int id, UpdateQuizRequestDto request)
    {
        var quiz = await _context.Quizzes.FirstOrDefaultAsync(q => q.Id == id && !q.IsDeleted);
        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        if (!string.IsNullOrEmpty(request.Title))
            quiz.Title = request.Title;
        if (request.Description != null)
            quiz.Description = request.Description;
        if (!string.IsNullOrEmpty(request.Subject))
            quiz.Subject = request.Subject;
        if (request.Questions != null && request.Questions.Any())
            quiz.QuestionsJson = JsonSerializer.Serialize(request.Questions, CamelCaseJson);
        if (request.Difficulty.HasValue)
        {
            var difficultyMap = new Dictionary<int, string> 
            { 
                { 1, "easy" }, 
                { 2, "medium" }, 
                { 3, "hard" } 
            };
            quiz.Difficulty = difficultyMap.ContainsKey(request.Difficulty.Value) ? difficultyMap[request.Difficulty.Value] : "medium";
        }
        if (request.DurationMinutes.HasValue)
            quiz.TimeLimit = request.DurationMinutes;

        quiz.UpdatedAt = DateTime.UtcNow;

        _context.Quizzes.Update(quiz);
        await _context.SaveChangesAsync();

        return MapToDto(quiz);
    }

    public async Task<QuizDto> PublishQuizAsync(int id)
    {
        var quiz = await _context.Quizzes.FirstOrDefaultAsync(q => q.Id == id && !q.IsDeleted);
        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        quiz.IsPublished = true;
        quiz.PublishedAt = DateTime.UtcNow;
        quiz.UpdatedAt = DateTime.UtcNow;

        _context.Quizzes.Update(quiz);
        await _context.SaveChangesAsync();

        return MapToDto(quiz);
    }

    public async Task<QuizDto> UnpublishQuizAsync(int id)
    {
        var quiz = await _context.Quizzes.FirstOrDefaultAsync(q => q.Id == id && !q.IsDeleted);
        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        quiz.IsPublished = false;
        quiz.UpdatedAt = DateTime.UtcNow;

        _context.Quizzes.Update(quiz);
        await _context.SaveChangesAsync();

        return MapToDto(quiz);
    }

    public async Task<bool> DeleteQuizAsync(int id)
    {
        var quiz = await _context.Quizzes.FirstOrDefaultAsync(q => q.Id == id);
        if (quiz == null)
            return false;

        quiz.IsDeleted = true;
        quiz.UpdatedAt = DateTime.UtcNow;

        _context.Quizzes.Update(quiz);
        await _context.SaveChangesAsync();

        return true;
    }

    public async Task<object> GetQuizStatsAsync(int id)
    {
        var quiz = await _context.Quizzes
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.Id == id && !q.IsDeleted);

        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        double averageScore = quiz.Attempts > 0 
            ? (double)quiz.TotalScore / quiz.Attempts 
            : 0;

        return new
        {
            TotalAttempts = quiz.Attempts,
            PassingAttempts = quiz.PassingAttempts,
            AverageScore = averageScore,
            PassRate = quiz.Attempts > 0 ? (quiz.PassingAttempts / (double)quiz.Attempts) * 100 : 0,
        };
    }

    public async Task<double> GetQuizAverageScoreAsync(int id)
    {
        var quiz = await _context.Quizzes
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.Id == id && !q.IsDeleted);

        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        return quiz.Attempts > 0 
            ? (double)quiz.TotalScore / quiz.Attempts 
            : 0;
    }

    private QuizDto MapToDto(Quiz quiz)
    {
        var questions = ParsePlayQuestions(quiz.QuestionsJson);
        return new QuizDto
        {
            Id = quiz.Id,
            Title = quiz.Title,
            Description = quiz.Description,
            SubjectId = quiz.SubjectId,
            ExamId = quiz.ExamId,
            Subject = quiz.Subject,
            QuestionsCount = questions.Count,
            Questions = questions,
            Difficulty = quiz.Difficulty,
            DurationMinutes = quiz.TimeLimit,
            IsPublished = quiz.IsPublished,
            TotalAttempts = quiz.Attempts,
            PassingAttempts = quiz.PassingAttempts,
            CreatedAt = quiz.CreatedAt,
            UpdatedAt = quiz.UpdatedAt,
            PublishedAt = quiz.PublishedAt,
            IsAIGenerated = quiz.IsAIGenerated,
            HiddenFromList = quiz.HiddenFromList,
        };
    }

    private static List<QuizPlayQuestionDto> ParsePlayQuestions(string questionsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(questionsJson) ? "[]" : questionsJson);
            return doc.RootElement.EnumerateArray().Select(q => new QuizPlayQuestionDto
            {
                Id = q.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "",
                Question = q.TryGetProperty("question", out var qEl) ? qEl.GetString() ?? "" : "",
                Options = q.TryGetProperty("options", out var optsEl) && optsEl.ValueKind == JsonValueKind.Array
                    ? optsEl.EnumerateArray().Select(o => o.GetString() ?? "").ToList()
                    : new List<string>(),
                Statement = q.TryGetProperty("statement", out var stEl) && stEl.ValueKind == JsonValueKind.String
                    ? stEl.GetString()
                    : null,
            }).ToList();
        }
        catch
        {
            return new List<QuizPlayQuestionDto>();
        }
    }

    /// <summary>
    /// Renvoie le quiz d'évaluation déjà généré pour cette épreuve, ou en
    /// génère un nouveau à partir du contenu réel du PDF (via le service
    /// Python /api/exam-quiz/generate) la première fois. Le quiz est ensuite
    /// réutilisé pour toutes les tentatives suivantes  régénérer à chaque
    /// fois donnerait des questions différentes d'une tentative à l'autre,
    /// rendant les scores incomparables.
    ///
    /// Exception : tant qu'AUCUNE tentative n'a encore été soumise
    /// (Attempts == 0), le quiz existant est régénéré avec la logique de
    /// génération la plus récente au lieu d'être simplement retourné tel
    /// quel. Sans ça, une épreuve dont le quiz avait été généré avant une
    /// amélioration du prompt (ex: 8 questions au lieu de la totalité, pas
    /// d'énoncé d'exercice) restait bloquée sur cette ancienne version pour
    /// toujours, même après correction du service de génération  puisqu'aucun
    /// score n'existe encore, rien n'est perdu à la régénérer.
    /// </summary>
    public async Task<bool> ExamQuizNeedsGenerationAsync(int examId)
    {
        var existing = await _context.Quizzes.AsNoTracking()
            .Where(q => q.ExamId == examId && !q.IsDeleted)
            .OrderByDescending(q => q.CreatedAt)
            .Select(q => new { q.Attempts })
            .FirstOrDefaultAsync();
        return existing == null || existing.Attempts <= 0;
    }

    public async Task<QuizDto> GetOrCreateExamQuizAsync(int examId)
    {
        var existing = await _context.Quizzes
            .Where(q => q.ExamId == examId && !q.IsDeleted)
            .OrderByDescending(q => q.CreatedAt)
            .FirstOrDefaultAsync();
        if (existing != null && existing.Attempts > 0)
            return MapToDto(existing);

        var exam = await _context.Exams.FirstOrDefaultAsync(e => e.Id == examId && !e.IsDeleted);
        if (exam == null)
            throw new KeyNotFoundException("Épreuve introuvable.");
        if (string.IsNullOrWhiteSpace(exam.DocumentUrl))
            throw new InvalidOperationException("Cette épreuve n'a pas de fichier PDF associé.");

        var (generated, errorDetail) = await _fastApiClient.GenerateExamQuizAsync(examId, exam.DocumentUrl, exam.Title, exam.Category);
        if (generated == null || generated.Count == 0)
        {
            // Si une régénération échoue (ex: service IA temporairement indisponible)
            // mais qu'une version précédente existe déjà, mieux vaut la renvoyer que
            // de bloquer complètement l'évaluation.
            if (existing != null)
                return MapToDto(existing);

            // Le message vient de Python quand disponible (ex: "PDF scanné, contenu
            // illisible") : un message générique identique dans tous les cas
            // masquait la vraie cause (dépendance manquante, S3, etc.) autant pour
            // l'utilisateur que pour le débogage.
            var message = !string.IsNullOrWhiteSpace(errorDetail)
                ? $"Impossible de générer une évaluation : {errorDetail}"
                : "Impossible de générer une évaluation : le service IA n'a pas répondu. Réessayez dans quelques instants.";
            throw new InvalidOperationException(message);
        }

        Quiz quiz;
        if (existing != null)
        {
            existing.QuestionsJson = JsonSerializer.Serialize(generated, CamelCaseJson);
            existing.TimeLimit = exam.DurationMinutes ?? existing.TimeLimit;
            existing.UpdatedAt = DateTime.UtcNow;
            quiz = existing;
        }
        else
        {
            quiz = new Quiz
            {
                Title = $"Évaluation  {exam.Title}",
                Description = $"Épreuve chronométrée générée à partir du contenu de « {exam.Title} ».",
                Subject = exam.Category ?? "Général",
                Difficulty = exam.Difficulty ?? "moyen",
                QuestionsJson = JsonSerializer.Serialize(generated, CamelCaseJson),
                TimeLimit = exam.DurationMinutes ?? 30,
                PassingScore = 50,
                SubjectId = exam.SubjectId,
                ExamId = examId,
                IsAIGenerated = true,
                IsPublished = true,
                PublishedAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
            };
            _context.Quizzes.Add(quiz);
        }

        await _context.SaveChangesAsync();

        _logger.LogInformation("Quiz d'évaluation (re)généré pour l'épreuve {ExamId} ({Count} questions)", examId, generated.Count);
        return MapToDto(quiz);
    }

    public async Task<QuizDto> GenerateAIQuizAsync(int userId, string? subject, string? topic, string? difficulty = null, GenerationSources? sources = null)
    {
        // Contrôle explicite du niveau (bouton "plus facile / plus dur" côté
        // élève), distinct du niveau scolaire résolu plus bas. Normalisé ici
        // car la valeur redescend telle quelle dans Quiz.Difficulty.
        var normalizedDifficulty = (difficulty ?? "").Trim().ToLowerInvariant();
        if (normalizedDifficulty is not ("easy" or "medium" or "hard"))
            normalizedDifficulty = "medium";

        var resolvedSubject = subject;

        // Repli 1 : matière où le dernier score de quiz est le plus faible.
        if (string.IsNullOrWhiteSpace(resolvedSubject))
        {
            var recentScores = await _context.QuizAttempts
                .Where(a => a.UserId == userId)
                .GroupBy(a => a.Quiz.Subject)
                .Select(g => new { Subject = g.Key, LatestScore = g.OrderByDescending(a => a.CompletedAt).First().Score })
                .ToListAsync();

            resolvedSubject = recentScores.OrderBy(s => s.LatestScore).FirstOrDefault()?.Subject;
        }

        // Repli 2 : catégorie de la dernière épreuve téléchargée. Un élève qui
        // vient d'arriver n'a pas encore de tentative de quiz, mais peut déjà
        // avoir consulté des épreuves  ça reste un signal réel, pas un choix
        // arbitraire.
        if (string.IsNullOrWhiteSpace(resolvedSubject))
        {
            resolvedSubject = await _context.DownloadHistories
                .Where(d => d.UserId == userId)
                .OrderByDescending(d => d.CreatedAt)
                .Join(_context.Subjects, d => d.SubjectId, s => s.Id, (d, s) => s.Category)
                .FirstOrDefaultAsync(c => !string.IsNullOrWhiteSpace(c));
        }

        // Repli 3 : ni quiz ni téléchargement  on laisse DeepSeek choisir une
        // matière pertinente à partir du niveau scolaire, de la moyenne
        // (bulletin, saisie par l'élève ou un parent lié) et des objectifs
        // actifs de l'élève (ex: « progresser en maths » dans un objectif).
        string? contextHint = null;
        // Classe du programme officiel choisie par l'élève (série comprise), sinon celle du profil.
        var level = await CurriculumContext.GradeAsync(_context, userId, await _context.Users.Where(u => u.Id == userId).Select(u => u.Level).FirstOrDefaultAsync());
        if (string.IsNullOrWhiteSpace(resolvedSubject))
        {
            var goals = await _context.Goals
                .Where(g => g.UserId == userId && g.Status == GoalStatus.Active)
                .OrderByDescending(g => g.CreatedAt)
                .Select(g => (g.Title ?? "") + (g.Description != null ? " : " + g.Description : ""))
                .Take(3)
                .ToListAsync();

            var latestGrade = await _context.AcademicRecords
                .Where(r => r.StudentId == userId)
                .OrderByDescending(r => r.SchoolYear)
                .Select(r => new { r.SchoolYear, r.AverageGrade })
                .FirstOrDefaultAsync();

            // Distinct de l'échec de génération IA plus bas (InvalidOperationException,
            // vraie panne de service → 503) : ici, rien n'a échoué, il manque juste de
            // quoi choisir une matière. Type d'exception différent pour que le
            // contrôleur puisse renvoyer 400 au lieu de 503 (qui déclenchait à tort le
            // log/monitoring "panne serveur" pour un cas normal de nouvel utilisateur).
            // Des sources choisies dans l'atelier suffisent : WinAI tire la matière de leur contenu.
            if (goals.Count == 0 && latestGrade == null && sources == null)
                throw new ArgumentException("Passe un quiz, télécharge une épreuve ou définis un objectif pour qu'on sache sur quelle matière t'entraîner.");

            var hints = new List<string>(goals);
            if (latestGrade != null)
                hints.Add($"Moyenne scolaire {latestGrade.SchoolYear} : {latestGrade.AverageGrade}/20");
            contextHint = string.Join("; ", hints);
        }

        // Anti-répétition : les questions des 2-3 derniers quiz IA de cet élève
        // sur cette même matière, pour que DeepSeek évite de les reposer telles
        // quelles  "régénérer" donnait sinon quasiment toujours le même quiz.
        var recentQuestionTexts = new List<string>();
        if (!string.IsNullOrWhiteSpace(resolvedSubject))
        {
            var recentQuizzesJson = await _context.Quizzes
                .Where(q => q.CreatedByUserId == userId && q.IsAIGenerated && q.Subject == resolvedSubject)
                .OrderByDescending(q => q.CreatedAt)
                .Take(3)
                .Select(q => q.QuestionsJson)
                .ToListAsync();

            foreach (var json in recentQuizzesJson)
            {
                if (recentQuestionTexts.Count >= 15) break;
                foreach (var q in ParsePlayQuestions(json))
                {
                    if (recentQuestionTexts.Count >= 15) break;
                    if (!string.IsNullOrWhiteSpace(q.Question))
                        recentQuestionTexts.Add(q.Question);
                }
            }
        }

        var questions = await _fastApiClient.GenerateSubjectQuizAsync(userId, resolvedSubject, topic, level, contextHint, normalizedDifficulty, recentQuestionTexts, sources);
        if (questions == null || questions.Questions.Count == 0)
            throw new InvalidOperationException("La génération du quiz a échoué, réessaie dans un instant.");

        resolvedSubject ??= questions.Subject ?? "Général";

        var quiz = new Quiz
        {
            Title = topic != null ? $"Quiz  {topic}" : $"Quiz  {resolvedSubject}",
            Description = $"Généré par WinAI pour cibler tes lacunes en {resolvedSubject}.",
            Subject = resolvedSubject,
            QuestionsJson = JsonSerializer.Serialize(questions.Questions, CamelCaseJson),
            Difficulty = questions.Difficulty ?? normalizedDifficulty,
            TimeLimit = 15,
            PassingScore = 50,
            IsAIGenerated = true,
            IsPublished = true,
            CreatedByUserId = userId,
            PublishedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
        };

        _context.Quizzes.Add(quiz);
        await _context.SaveChangesAsync();

        _logger.LogInformation("Quiz d'entraînement IA généré pour l'utilisateur {UserId} en {Subject} ({Count} questions)", userId, resolvedSubject, questions.Questions.Count);
        return MapToDto(quiz);
    }

    private QuizAttemptDto MapAttemptToDto(QuizAttempt attempt)
    {
        return new QuizAttemptDto
        {
            Id = attempt.Id,
            QuizId = attempt.QuizId,
            UserId = attempt.UserId,
            Score = attempt.Score,
            TimeSpentSeconds = attempt.TimeSpentSeconds ?? 0,
            Passed = attempt.Passed,
            CompletedAt = attempt.CompletedAt,
        };
    }

    public async Task<IEnumerable<QuizDto>> GetMyGeneratedQuizzesAsync(int userId, bool includeHidden = false, int page = 1, int pageSize = 50)
    {
        var query = _context.Quizzes
            .AsNoTracking()
            .Where(q => q.CreatedByUserId == userId && q.IsAIGenerated);

        if (!includeHidden)
            query = query.Where(q => !q.HiddenFromList);

        var quizzes = await query
            .OrderByDescending(q => q.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        return quizzes.Select(MapToDto);
    }

    public async Task HideQuizAsync(int userId, int id, bool hide)
    {
        var quiz = await _context.Quizzes.FirstOrDefaultAsync(q => q.Id == id);
        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        if (!quiz.IsAIGenerated || quiz.CreatedByUserId != userId)
            throw new UnauthorizedAccessException("Tu ne peux masquer que les quiz que tu as toi-même générés.");

        quiz.HiddenFromList = hide;
        quiz.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
    }

    public async Task SetQuizDifficultyFeedbackAsync(int userId, int id, string feedback)
    {
        var quiz = await _context.Quizzes.FirstOrDefaultAsync(q => q.Id == id);
        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        if (!quiz.IsAIGenerated || quiz.CreatedByUserId != userId)
            throw new UnauthorizedAccessException("Tu ne peux signaler que les quiz que tu as toi-même générés.");

        quiz.DifficultyFeedback = feedback.Length > 500 ? feedback[..500] : feedback;
        quiz.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
    }

    public async Task ClearMyQuizHistoryAsync(int userId)
    {
        // Hard-delete uniquement les quiz DÉJÀ masqués : "Vider l'historique"
        // reste un geste réfléchi sur ce qu'on a déjà retiré de la liste
        // active, jamais un moyen accidentel d'effacer un quiz encore visible.
        var hidden = await _context.Quizzes
            .Where(q => q.CreatedByUserId == userId && q.IsAIGenerated && q.HiddenFromList && !q.IsDeleted)
            .ToListAsync();

        foreach (var quiz in hidden)
        {
            quiz.IsDeleted = true;
            quiz.UpdatedAt = DateTime.UtcNow;
        }

        await _context.SaveChangesAsync();
    }

    public async Task DeleteMyAttemptAsync(int userId, int attemptId)
    {
        var attempt = await _context.QuizAttempts.FirstOrDefaultAsync(a => a.Id == attemptId);
        if (attempt == null)
            throw new KeyNotFoundException($"Tentative {attemptId} introuvable.");
        if (attempt.UserId != userId)
            throw new UnauthorizedAccessException("Tu ne peux supprimer que tes propres tentatives.");
        if (attempt.AssignmentId != null)
            throw new InvalidOperationException("Cette tentative répond à un devoir de classe : elle est conservée pour la correction de ton professeur.");

        await RemoveAttemptsAsync(new List<QuizAttempt> { attempt });
    }

    public async Task<int> ClearMyAttemptsAsync(int userId)
    {
        var attempts = await _context.QuizAttempts
            .Where(a => a.UserId == userId && a.AssignmentId == null)
            .ToListAsync();
        if (attempts.Count == 0) return 0;

        await RemoveAttemptsAsync(attempts);
        return attempts.Count;
    }

    /// <summary>
    /// Supprime des tentatives en gardant les statistiques des quiz justes
    /// (Attempts / PassingAttempts / TotalScore étaient incrémentés à la
    /// soumission) et efface les erreurs de révision (QuizMistake) qui en
    /// provenaient. Aucune clé étrangère ne pointe vers QuizAttempt
    /// (Submission.QuizAttemptId et QuizMistake.QuizAttemptId sont de simples
    /// entiers), et les tentatives de devoir sont exclues en amont.
    /// </summary>
    private async Task RemoveAttemptsAsync(List<QuizAttempt> attempts)
    {
        var quizIds = attempts.Select(a => a.QuizId).Distinct().ToList();
        var quizzes = await _context.Quizzes.Where(q => quizIds.Contains(q.Id)).ToListAsync();

        foreach (var group in attempts.GroupBy(a => a.QuizId))
        {
            var quiz = quizzes.FirstOrDefault(q => q.Id == group.Key);
            if (quiz == null) continue;
            quiz.Attempts = Math.Max(0, quiz.Attempts - group.Count());
            quiz.PassingAttempts = Math.Max(0, quiz.PassingAttempts - group.Count(a => a.Score >= (decimal)PASSING_SCORE));
            quiz.TotalScore = Math.Max(0, quiz.TotalScore - group.Sum(a => a.Score));
            quiz.UpdatedAt = DateTime.UtcNow;
        }

        var attemptIds = attempts.Select(a => a.Id).ToList();
        var mistakes = await _context.QuizMistakes
            .Where(m => m.QuizAttemptId != null && attemptIds.Contains(m.QuizAttemptId.Value))
            .ToListAsync();
        _context.QuizMistakes.RemoveRange(mistakes);

        _context.QuizAttempts.RemoveRange(attempts);
        await _context.SaveChangesAsync();
    }

    public async Task DeleteMyQuizAsync(int userId, int id)
    {
        var quiz = await _context.Quizzes.FirstOrDefaultAsync(q => q.Id == id);
        if (quiz == null)
            throw new KeyNotFoundException($"Quiz with id {id} not found");

        if (!quiz.IsAIGenerated || quiz.CreatedByUserId != userId)
            throw new UnauthorizedAccessException("Tu ne peux supprimer que les quiz que tu as toi-même générés.");

        quiz.IsDeleted = true;
        quiz.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
    }
}
