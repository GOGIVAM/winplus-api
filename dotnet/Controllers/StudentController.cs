using Backend.Utils;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Services;
using Backend.Extensions;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Microsoft.AspNetCore.Http;

namespace Backend.Controllers;

/// <summary>
/// Controller pour les données des étudiants (StudentDashboard)
/// </summary>
[ApiController]
[Route("api/student")]
[Produces("application/json")]
[Authorize]
public class StudentController : ControllerBase
{
    private readonly ILogger<StudentController> _logger;
    private readonly ApplicationDbContext _db;
    private readonly IDailyScoreService _dailyScore;
    private readonly IAssignmentService _assignmentService;
    private readonly IStorageService? _storage;

    public StudentController(ILogger<StudentController> logger, ApplicationDbContext db, IDailyScoreService dailyScore, IAssignmentService assignmentService, IStorageService? storage = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _db = db;
        _dailyScore = dailyScore;
        _assignmentService = assignmentService;
        _storage = storage;
    }

    /// <summary>Devoirs des classes où l'élève est inscrit (Module 4).</summary>
    [HttpGet("assignments")]
    public async Task<IActionResult> GetAssignments()
    {
        var studentId = User.GetUserId();
        var assignments = await _assignmentService.GetStudentAssignmentsAsync(studentId);
        return Ok(new { data = assignments, success = true });
    }

    /// <summary>Soumet une copie pour un devoir (texte et/ou fichier déjà uploadé).</summary>
    [HttpPost("assignments/{id:entityref}/submit")]
    public async Task<IActionResult> SubmitAssignment([FromRoute(Name = "id")] string idRef, [FromBody] StudentSubmitRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Assignments) is not { } id) return NotFound();
        try
        {
            var studentId = User.GetUserId();
            var submission = await _assignmentService.StudentSubmitAsync(studentId, id, request);
            return Ok(new { data = submission, success = true });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    /// <summary>
    /// Soumet une copie avec son fichier (07/12/2026) : PDF, photo ou document, et un texte
    /// facultatif. Le fichier est rangé dans le bucket privé ; il est supprimé si la remise est
    /// refusée (pas dans la classe, déjà rendu…).
    /// </summary>
    [HttpPost("assignments/{id:entityref}/submit-file")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(SubmissionFiles.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> SubmitAssignmentFile([FromRoute(Name = "id")] string idRef, IFormFile? file, [FromForm] string? content)
    {
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Assignments) is not { } id) return NotFound();
        if (SubmissionFiles.Validate(file) is { } invalid) return BadRequest(new { success = false, error = invalid });
        if (_storage == null) return StatusCode(503, new { success = false, error = "Stockage indisponible." });

        var studentId = User.GetUserId();
        string url;
        try { url = await SubmissionFiles.PutAsync(_storage, file!, id, studentId, HttpContext.RequestAborted); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Envoi du fichier de copie impossible (devoir {AssignmentId})", id);
            return StatusCode(500, new { success = false, error = "Envoi du fichier impossible, réessaie." });
        }

        try
        {
            var submission = await _assignmentService.StudentSubmitAsync(studentId, id,
                new StudentSubmitRequestDto { Content = string.IsNullOrWhiteSpace(content) ? null : content.Trim(), FileUrl = url });
            return Ok(new { data = submission, success = true });
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            try { await _storage.DeleteAsync(url); } catch { /* fichier orphelin sans conséquence */ }
            return ex is KeyNotFoundException
                ? NotFound(new { success = false, error = ex.Message })
                : BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Récupère les statistiques de l'étudiant avec priorités, objectifs et événements à venir
    /// </summary>
    [HttpGet("stats")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetStats()
    {
        try
        {
            var userId = User.GetUserId();

            var totalCoursesEnrolled = await _db.Enrollments
                .CountAsync(e => e.UserId == userId);

            var coursesCompleted = await _db.Enrollments
                .CountAsync(e => e.UserId == userId && e.IsCompleted);

            var histories = await _db.LearningHistories
                .Where(h => h.UserId == userId)
                .Select(h => new { h.QuizScore, h.TimeSpentSeconds, h.ActivityType })
                .ToListAsync();

            // Moyenne des quiz réellement notés (QuizAttempts, en POURCENTAGE de 0 à 100), toutes dates.
            // Avant le 27/11/2026 : lue sur LearningHistories.QuizScore, presque jamais rempli, d'où « 0/20 ».
            // Absente (champ omis) sans aucun quiz noté.
            var attemptScores = await _db.QuizAttempts.AsNoTracking().Where(a => a.UserId == userId)
                .Select(a => a.Score).ToListAsync();
            double? averageScore = attemptScores.Count > 0 ? (double)attemptScores.Average() : null;

            var totalTimeSeconds = histories.Sum(h => h.TimeSpentSeconds ?? 0);

            var quizCompleted = Math.Max(attemptScores.Count, histories.Count(h =>
                h.ActivityType != null && h.ActivityType.ToLower().Contains("quiz")));

            // ── Téléchargements et objectif de la semaine ──────────────────────
            // Avant : jamais calculés ici, donc la carte « Épreuves téléchargées »
            // et l'anneau d'objectif du dashboard restaient figés même après
            // consultation d'une épreuve (SubjectsController.ViewStream écrit
            // pourtant bien dans DownloadHistories à chaque fois).
            var totalDownloads = await _db.DownloadHistories.CountAsync(d => d.UserId == userId);

            var sevenDaysAgo = DateTime.UtcNow.Date.AddDays(-6);
            var recentDownloadDates = await _db.DownloadHistories
                .Where(d => d.UserId == userId && d.CreatedAt >= sevenDaysAgo)
                .Select(d => d.CreatedAt.Date)
                .ToListAsync();
            var weeklyDownloadTrend = Enumerable.Range(0, 7)
                .Select(i => recentDownloadDates.Count(d => d == sevenDaysAgo.AddDays(i)))
                .ToList();
            var weeklyDownloads = weeklyDownloadTrend.Sum();

            var weeklyQuizCompleted = await _db.QuizAttempts
                .CountAsync(q => q.UserId == userId && q.IsCompleted && q.CompletedAt >= sevenDaysAgo);

            var recentSessionMinutes = await _db.StudySessions
                .Where(s => s.UserId == userId && s.CreatedAt >= sevenDaysAgo)
                .Select(s => new { s.CreatedAt, s.Duration })
                .ToListAsync();
            var weeklyStudyHours = Enumerable.Range(0, 7)
                .Select(i => Math.Round(recentSessionMinutes
                    .Where(s => s.CreatedAt.Date == sevenDaysAgo.AddDays(i))
                    .Sum(s => s.Duration) / 60d, 1))
                .ToList();

            // Lundi 00:00 UTC de la semaine en cours (même calcul que WeeklyGoalController).
            var todayUtc = DateTime.UtcNow.Date;
            var weekStart = DateTime.SpecifyKind(todayUtc.AddDays(-(((int)todayUtc.DayOfWeek + 6) % 7)), DateTimeKind.Utc);
            var goal = await _db.WeeklyGoals.AsNoTracking()
                .FirstOrDefaultAsync(g => g.UserId == userId && g.WeekStart == weekStart);
            var weeklyGoal = goal == null ? null : new
            {
                studyHoursTarget = goal.StudyHoursTarget,
                quizTarget = goal.QuizTarget,
                downloadsTarget = goal.DownloadsTarget,
            };

            var priorities = await _db.Goals
                .Where(g => g.UserId == userId && g.Status == GoalStatus.Active)
                .OrderBy(g => g.TargetDate)
                .Take(5)
                .Select(g => new
                {
                    g.Id,
                    g.Title,
                    g.Description,
                    g.Type,
                    g.Progress,
                    g.Status,
                    g.TargetDate,
                    g.CreatedAt
                })
                .ToListAsync();

            var goals = await _db.Goals
                .Where(g => g.UserId == userId)
                .OrderByDescending(g => g.CreatedAt)
                .Select(g => new
                {
                    g.Id,
                    g.Title,
                    g.Description,
                    g.Type,
                    g.Progress,
                    g.Status,
                    g.ProposedByUserId,
                    g.TargetDate,
                    g.CreatedAt,
                    g.CompletedAt
                })
                .ToListAsync();

            var upcomingEvents = await _db.Events
                .Where(e => e.StartDate > DateTime.UtcNow && !e.IsDeleted)
                .OrderBy(e => e.StartDate)
                .Take(5)
                .Select(e => new
                {
                    e.Id,
                    e.Title,
                    e.Description,
                    e.StartDate,
                    e.EndDate,
                    e.Location,
                    e.EventType
                })
                .ToListAsync();

            // Champs à plat : le dashboard (Dashboard.jsx) lit stats.totalDownloads,
            // stats.weeklyGoal, etc. directement sur l'objet renvoyé par
            // /student/stats, pas sous un sous-objet « stats » imbriqué.
            var data = new
            {
                totalCoursesEnrolled,
                coursesCompleted,
                averageScore = averageScore.HasValue ? Math.Round(averageScore.Value, 2) : (double?)null,
                // Même moyenne en note sur 20 (décision de Georges : notes d'élève sur 20 partout), prête à afficher.
                averageScore20 = averageScore.HasValue ? Math.Round(averageScore.Value / 5, 1) : (double?)null,
                totalTimeSeconds,
                hoursSpent = Math.Round(totalTimeSeconds / 3600d, 1),
                quizCompleted,
                totalDownloads,
                weeklyDownloads,
                weeklyDownloadTrend,
                weeklyQuizCompleted,
                weeklyStudyHours,
                weeklyGoal,
                priorities,
                goals,
                upcomingEvents
            };

            return Ok(new { data, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting student stats");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les cours à reprendre (continue studying)
    /// </summary>
    [HttpGet("learning/continue")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetLearningContinue()
    {
        try
        {
            var userId = User.GetUserId();
            var courses = await _db.Enrollments
                .Where(e => e.UserId == userId && !e.IsCompleted)
                .Include(e => e.Subject)
                .OrderByDescending(e => e.EnrolledAt)
                .Take(6)
                .Select(e => new
                {
                    subjectId = e.SubjectId,
                    title = e.Subject != null ? e.Subject.Title : null,
                    progress = e.ProgressPercentage,
                    thumbnailUrl = e.Subject != null ? e.Subject.ThumbnailUrl : null,
                    category = e.Subject != null ? e.Subject.Category : null
                })
                .ToListAsync();
            return Ok(new { data = courses, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting continue studying");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les examens recommandés.
    ///
    /// Note de décision (Module 16, lot 6) : cet endpoint et GetPriorities
    /// ci-dessous utilisent un tri/filtre déterministe (Goals, Enrollment.
    /// ProgressPercentage, Users.Level), sans appel à un modèle de langage.
    /// Décision du 2026-10-08 : aucun changement. Un tri déterministe sur
    /// des critères déjà pertinents (progression, échéance d'objectif,
    /// niveau) est prévisible et rapide ; y substituer un appel LLM
    /// ajouterait de la latence et un coût de token pour un gain non démontré
    /// sur ces deux listes précises (contrairement aux générateurs de
    /// contenu de quiz/révision, où le LLM produit du contenu nouveau). Si
    /// une personnalisation plus fine s'avère nécessaire plus tard (ex.
    /// pondérer par lacunes WinAI), ce sera un changement ciblé, pas un
    /// changement par principe.
    /// </summary>
    [HttpGet("exams/recommended")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetExamsRecommended()
    {
        try
        {
            var userId = User.GetUserId();
            var user = await _db.Users.AsNoTracking()
                .Select(u => new { u.Id, u.Level })
                .FirstOrDefaultAsync(u => u.Id == userId);

            var alreadyDownloaded = await _db.DownloadHistories
                .Where(d => d.UserId == userId && d.ExamId != null)
                .Select(d => d.ExamId!.Value)
                .ToListAsync();

            var query = _db.Exams
                .Where(e => e.IsPublished && !e.IsDeleted && !alreadyDownloaded.Contains(e.Id));

            if (!string.IsNullOrEmpty(user?.Level))
                query = query.Where(e => e.Level == user.Level || e.Level == null);

            var exams = await query
                .OrderByDescending(e => e.DownloadCount)
                .Take(5)
                .Select(e => new
                {
                    e.Id,
                    e.Title,
                    e.Description,
                    e.ExamType,
                    e.Category,
                    e.Level,
                    e.Year,
                    e.DurationMinutes,
                    e.DownloadCount,
                    e.ThumbnailUrl
                })
                .ToListAsync();
            return Ok(new { data = exams, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting recommended exams");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les priorités du jour
    /// </summary>
    [HttpGet("priorities/today")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetTodayPriorities()
    {
        try
        {
            var userId = User.GetUserId();
            var priorities = new List<object>();

            // Active goals nearing deadline
            var goals = await _db.Goals
                .Where(g => g.UserId == userId && g.Status == GoalStatus.Active)
                .OrderBy(g => g.TargetDate)
                .Take(3)
                .Select(g => new
                {
                    type = "goal",
                    id = g.Id,
                    title = g.Title,
                    progress = g.Progress,
                    targetDate = g.TargetDate
                })
                .ToListAsync();
            priorities.AddRange(goals.Cast<object>());

            // In-progress enrollments with low progress
            var inProgress = await _db.Enrollments
                .Where(e => e.UserId == userId && !e.IsCompleted && e.ProgressPercentage < 50)
                .Include(e => e.Subject)
                .OrderBy(e => e.ProgressPercentage)
                .Take(3)
                .Select(e => new
                {
                    type = "course",
                    id = e.SubjectId,
                    title = e.Subject != null ? e.Subject.Title : null,
                    progress = (int)e.ProgressPercentage,
                    targetDate = (DateTime?)null
                })
                .ToListAsync();
            priorities.AddRange(inProgress.Cast<object>());

            return Ok(new { data = priorities.Take(5), success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting today priorities");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les événements à venir
    /// </summary>
    [HttpGet("events/upcoming")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUpcomingEvents([FromQuery] int limit = 5)
    {
        try
        {
            if (limit < 1 || limit > 20) limit = 5;
            var events = await _db.Events
                .Where(e => e.StartDate > DateTime.UtcNow && !e.IsDeleted)
                .OrderBy(e => e.StartDate)
                .Take(limit)
                .Select(e => new
                {
                    e.Id,
                    e.Title,
                    e.Description,
                    e.StartDate,
                    e.EndDate,
                    e.Location,
                    e.EventType
                })
                .ToListAsync();
            return Ok(new { data = events, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting upcoming events");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les objectifs de l'étudiant
    /// </summary>
    [HttpGet("goals")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetGoals()
    {
        try
        {
            var userId = User.GetUserId();
            var goals = await _db.Goals
                .Where(g => g.UserId == userId)
                .OrderByDescending(g => g.CreatedAt)
                .Select(g => new
                {
                    g.Id,
                    g.Title,
                    g.Description,
                    g.Type,
                    g.Progress,
                    g.Status,
                    g.ProposedByUserId,
                    g.TargetDate,
                    g.CreatedAt,
                    g.CompletedAt
                })
                .ToListAsync();
            return Ok(new { data = goals, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting student goals");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les statistiques de l'étudiant (alias de /stats sans priorities/goals/events)
    /// </summary>
    [HttpGet("statistics")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetStatistics()
    {
        try
        {
            var userId = User.GetUserId();

            var totalCoursesEnrolled = await _db.Enrollments
                .CountAsync(e => e.UserId == userId);

            var completedCourses = await _db.Enrollments
                .CountAsync(e => e.UserId == userId && e.IsCompleted);

            var histories = await _db.LearningHistories
                .Where(h => h.UserId == userId)
                .Select(h => new { h.QuizScore, h.TimeSpentSeconds, h.ActivityType })
                .ToListAsync();

            // Moyenne des quiz réellement notés (QuizAttempts, en POURCENTAGE de 0 à 100), toutes dates.
            // Avant le 27/11/2026 : lue sur LearningHistories.QuizScore, presque jamais rempli, d'où « 0/20 ».
            // Absente (champ omis) sans aucun quiz noté.
            var attemptScores = await _db.QuizAttempts.AsNoTracking().Where(a => a.UserId == userId)
                .Select(a => a.Score).ToListAsync();
            double? averageScore = attemptScores.Count > 0 ? (double)attemptScores.Average() : null;

            var totalTimeSeconds = histories.Sum(h => h.TimeSpentSeconds ?? 0);

            var quizCompleted = Math.Max(attemptScores.Count, histories.Count(h =>
                h.ActivityType != null && h.ActivityType.ToLower().Contains("quiz")));

            var data = new
            {
                totalCoursesEnrolled,
                completedCourses,
                averageScore = averageScore.HasValue ? Math.Round(averageScore.Value, 2) : (double?)null,
                // Même moyenne en note sur 20 (décision de Georges : notes d'élève sur 20 partout), prête à afficher.
                averageScore20 = averageScore.HasValue ? Math.Round(averageScore.Value / 5, 1) : (double?)null,
                totalTimeSeconds,
                quizCompleted
            };

            return Ok(new { data, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting student statistics");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Historique de scores journaliers pour le graphique d'analyse
    /// </summary>
    [HttpGet("score-history")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetScoreHistory([FromQuery] string period = "30d")
    {
        try
        {
            var userId = User.GetUserId();
            var history = await _dailyScore.GetScoreHistoryAsync(userId, period);
            return Ok(new { success = true, history });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting score history");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère la progression des cours de l'étudiant
    /// </summary>
    [HttpGet("progress")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetProgress()
    {
        try
        {
            var userId = User.GetUserId();

            var enrollments = await _db.Enrollments
                .Where(e => e.UserId == userId)
                .Select(e => new
                {
                    e.SubjectId,
                    subjectTitle = e.Subject != null ? e.Subject.Title : null,
                    e.IsCompleted,
                    e.ProgressPercentage,
                    e.EnrolledAt
                })
                .ToListAsync();

            var mastered   = enrollments.Where(e => e.IsCompleted).ToList();
            var inProgress = enrollments.Where(e => !e.IsCompleted && e.ProgressPercentage > 0).ToList();
            var difficult  = enrollments.Where(e => !e.IsCompleted && e.ProgressPercentage == 0).ToList();

            var data = new
            {
                total      = enrollments.Count,
                mastered   = new { count = mastered.Count,   items = mastered },
                inProgress = new { count = inProgress.Count, items = inProgress },
                difficult  = new { count = difficult.Count,  items = difficult }
            };

            return Ok(new { data, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting student progress");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Retourne les liaisons de l'étudiant (parents, profs, institution).</summary>
    [HttpGet("links")]
    [Authorize(Roles = "student")]
    public async Task<IActionResult> GetMyLinks()
    {
        try
        {
            var me = User.GetUserId();

            var parents = await _db.ParentStudentLinks
                .AsNoTracking()
                .Where(l => l.StudentId == me && l.Status == "accepted")
                .Include(l => l.Parent)
                .Select(l => new
                {
                    l.Parent!.Id,
                    l.Parent.FirstName,
                    l.Parent.LastName,
                    l.Parent.AvatarUrl,
                    Role = "parent",
                })
                .ToListAsync();

            // Classes de l'élève, séparées des professeurs : une classe est un
            // groupe encadré par un professeur, pas une personne du réseau.
            var classes = await _db.TeacherClassStudents
                .AsNoTracking()
                .Where(tcs => tcs.StudentId == me && tcs.TeacherClass!.IsActive)
                .OrderBy(tcs => tcs.TeacherClass!.Name)
                .Select(tcs => new
                {
                    tcs.TeacherClass!.Id,
                    tcs.TeacherClass.Name,
                    tcs.TeacherClass.Level,
                    tcs.TeacherClass.AcademicYear,
                    Teacher = new
                    {
                        tcs.TeacherClass.Teacher!.Id,
                        tcs.TeacherClass.Teacher.FirstName,
                        tcs.TeacherClass.Teacher.LastName,
                        tcs.TeacherClass.Teacher.AvatarUrl,
                    },
                })
                .ToListAsync();

            // Professeurs : une seule entrée par professeur (liaison directe ou
            // via une classe), sans répéter le même professeur pour chaque classe.
            var teachersViaClass = classes
                .Select(c => new { c.Teacher.Id, c.Teacher.FirstName, c.Teacher.LastName, c.Teacher.AvatarUrl })
                .ToList();

            var teachersDirect = await _db.TeacherStudentLinks
                .AsNoTracking()
                .Where(l => l.StudentId == me && l.Status == "accepted")
                .Include(l => l.Teacher)
                .Select(l => new
                {
                    l.Teacher!.Id,
                    l.Teacher.FirstName,
                    l.Teacher.LastName,
                    l.Teacher.AvatarUrl,
                })
                .ToListAsync();

            var teachers = teachersDirect.Concat(teachersViaClass)
                .GroupBy(t => t.Id)
                .Select(g => g.First())
                .Select(t => new { t.Id, t.FirstName, t.LastName, t.AvatarUrl, Role = "teacher" })
                .ToList();

            object? institution = null;
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == me);
            if (user?.InstitutionId != null)
            {
                var inst = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == user.InstitutionId);
                if (inst != null)
                    institution = new { inst.Id, inst.FirstName, inst.LastName, inst.AvatarUrl };
            }

            var groups = await _db.StudyGroupMembers
                .AsNoTracking()
                .Where(m => m.UserId == me)
                .Include(m => m.StudyGroup)
                .Select(m => new { m.StudyGroup!.Id, m.StudyGroup.Name })
                .ToListAsync();

            return Ok(new
            {
                parents,
                teachers,
                classes,
                institution,
                groups,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting student links");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Demandes de liaison parentale en attente de ma réponse (US consentement,
    /// symétrique à GET /api/teacher-links/pending). Un parent ne voit jamais
    /// les notes/messages/activité de son enfant tant que celui-ci n'a pas
    /// accepté ici  avant ce correctif, ParentController.AddChild liait
    /// instantanément sans qu'aucun flux de consentement n'existe.
    /// </summary>
    [HttpGet("parent-link-requests")]
    [Authorize(Roles = "student")]
    public async Task<IActionResult> GetPendingParentLinkRequests()
    {
        var me = User.GetUserId();
        var pending = await _db.ParentStudentLinks
            .AsNoTracking()
            .Where(l => l.StudentId == me && l.Status == "pending")
            .Include(l => l.Parent)
            .Select(l => new
            {
                l.Id,
                l.CreatedAt,
                Parent = new { l.Parent!.Id, l.Parent.FirstName, l.Parent.LastName, l.Parent.AvatarUrl, l.Parent.Email, l.Parent.Phone },
            })
            .ToListAsync();

        return Ok(pending);
    }

    /// <summary>Accepte une demande de liaison parentale.</summary>
    [HttpPut("parent-link-requests/{id:int}/accept")]
    [Authorize(Roles = "student")]
    public async Task<IActionResult> AcceptParentLinkRequest(int id)
    {
        var me = User.GetUserId();
        var link = await _db.ParentStudentLinks.FindAsync(id);
        if (link == null || link.StudentId != me) return NotFound();

        // Lot 9.7b : children.max du plan du parent appliqué à l'acceptation
        // (seuls les liens déjà acceptés comptent ici).
        var entitlements = HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IEntitlementService>();
        var verdict = await Backend.Services.Entitlements.ParentLinkLimits.CheckNewLinkAsync(_db, entitlements, link.ParentId, me, countPending: false);
        if (!verdict.Allowed)
            return Conflict(new { error = "Le plan de ce parent ne couvre plus d'enfant supplémentaire. Il doit passer à un plan supérieur avant que tu acceptes.", code = "children_limit" });

        link.Status = "accepted";
        link.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        entitlements.Invalidate();
        // 08/12/2026 : le parent apprend que son enfant a accepté (avant, rien ne le lui disait).
        await Backend.Services.LinkNotifications.NotifyAsync(HttpContext, _db, _logger, me, link.ParentId,
            _ => new("Liaison acceptée", "Link accepted"),
            n => new($"{(n.Length > 0 ? n : "Votre enfant")} a accepté votre demande : vous suivez maintenant sa progression.",
                     $"{(n.Length > 0 ? n : "Your child")} accepted your request: you can now follow their progress."),
            "parent_link", "ParentStudentLink", link.Id);
        return Ok(new { success = true });
    }

    /// <summary>Refuse une demande de liaison parentale.</summary>
    [HttpPut("parent-link-requests/{id:int}/reject")]
    [Authorize(Roles = "student")]
    public async Task<IActionResult> RejectParentLinkRequest(int id)
    {
        var me = User.GetUserId();
        var link = await _db.ParentStudentLinks.FindAsync(id);
        if (link == null || link.StudentId != me) return NotFound();

        link.Status = "rejected";
        link.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    // ── Rattachements à une institution (suivi 17.14) ───────────────────

    /// <summary>
    /// Mes rattachements à une institution, avec leur statut de confirmation
    /// (pending | accepted | refused). Tant que l'élève n'a pas accepté,
    /// l'institution ne peut ni réserver, ni payer, ni attribuer un tuteur
    /// pour lui ; ses autres fonctions (annuaire, suivi) ne changent pas.
    /// </summary>
    [HttpGet("institution-attachments")]
    public async Task<IActionResult> GetInstitutionAttachments()
    {
        var me = User.GetUserId();
        var items = await _db.InstitutionStudents.AsNoTracking()
            .Where(s => s.StudentId == me && s.IsActive && s.Institution != null && !s.Institution.IsDeleted)
            .OrderBy(s => s.ConfirmationStatus == InstitutionAttachmentStatuses.Pending ? 0 : 1).ThenByDescending(s => s.CreatedAt)
            .Select(s => new
            {
                s.Id,
                institutionId = s.InstitutionId,
                institutionName = s.Institution!.Name,
                city = s.Institution.City,
                groupName = s.GroupName,
                level = s.Level,
                status = s.ConfirmationStatus,
                createdAt = s.CreatedAt,
                respondedAt = s.RespondedAt,
            })
            .ToListAsync();
        return Ok(new { data = items, pendingCount = items.Count(i => i.status == InstitutionAttachmentStatuses.Pending), success = true });
    }

    /// <summary>Accepte le rattachement : l'institution peut alors réserver, payer et attribuer un tuteur pour moi.</summary>
    [HttpPut("institution-attachments/{id:int}/accept")]
    public Task<IActionResult> AcceptInstitutionAttachment(int id) => RespondInstitutionAttachmentAsync(id, InstitutionAttachmentStatuses.Accepted);

    /// <summary>Refuse le rattachement pour le tutorat. Réversible : l'élève peut accepter plus tard.</summary>
    [HttpPut("institution-attachments/{id:int}/refuse")]
    public Task<IActionResult> RefuseInstitutionAttachment(int id) => RespondInstitutionAttachmentAsync(id, InstitutionAttachmentStatuses.Refused);

    private async Task<IActionResult> RespondInstitutionAttachmentAsync(int id, string status)
    {
        var me = User.GetUserId();
        var link = await _db.InstitutionStudents.FirstOrDefaultAsync(s => s.Id == id && s.StudentId == me && s.IsActive);
        if (link == null) return NotFound(new { success = false, error = "Rattachement introuvable." });

        // Idempotent : répondre deux fois la même chose ne change rien.
        if (link.ConfirmationStatus != status)
        {
            link.ConfirmationStatus = status;
            link.RespondedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            // Lot 9.7b (étude 2.3) : un siège de licence est attribué au
            // rattachement accepté, s'il en reste ; il est libéré au refus.
            var licenses = Backend.Services.Entitlements.InstitutionLicenseService.For(_db, HttpContext?.RequestServices);
            if (status == InstitutionAttachmentStatuses.Accepted)
            {
                await licenses.TryAutoAssignAsync(link.InstitutionId, SeatKinds.Student, me);
                // 03/12/2026 (étape 1.2) : le groupe saisi à l'import (classe, session ou groupe) est le groupe réel
                // de l'établissement ; l'élève y est placé à son acceptation, jamais avant.
                await Backend.Services.InstitutionEnrollment.PlaceInGroupAsync(_db, link.InstitutionId, me, link.GroupName, link.Level);
            }
            else
            {
                var seats = await _db.InstitutionSeats.Where(s => s.UserId == me && s.Kind == SeatKinds.Student && s.ReleasedAt == null
                                                               && s.License!.InstitutionId == link.InstitutionId).ToListAsync();
                foreach (var seat in seats) seat.ReleasedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync();
                Backend.Services.Entitlements.EntitlementService.InvalidateAll();
            }
        }
        return Ok(new { success = true, data = new { link.Id, status = link.ConfirmationStatus, respondedAt = link.RespondedAt } });
    }

    /// <summary>
    /// GET /api/student/peer-comparison
    /// Compare la moyenne de l'élève avec ses pairs anonymes sur 30 jours.
    ///   ?scope=class|level|platform (platform par défaut, comportement historique) ; &amp;subjectId= facultatif.
    /// hasData = la comparaison est possible ; sinon reason (no_scores, no_class, no_level, group_too_small)
    /// et reasonMessage, phrase prête à afficher. subjects[] : une ligne par matière travaillée.
    /// Voir PeerComparisonService.
    /// </summary>
    [HttpGet("peer-comparison")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetPeerComparison([FromServices] IPeerComparisonService peers,
        [FromQuery] string? scope, [FromQuery] int? subjectId, CancellationToken ct)
    {
        try
        {
            return Ok(await peers.ComputeAsync(User.GetUserId(), scope, subjectId, ct));
        }
        catch (PeerComparisonException ex)
        {
            return BadRequest(new { success = false, code = ex.Code, error = ex.Message, message = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting peer comparison");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    // GET /api/student/download-history vit dans StudentReportsController (même
    // route, historique filtrable par période) : la doublonner ici provoquait un
    // AmbiguousMatchException à chaque appel (500 systématique côté client).
    // GET /api/student/reports vit aussi dans StudentReportsController (rapport par période) :
    // la déclarer ici en plus provoquait un AmbiguousMatchException, donc un 500 à chaque appel.
}
