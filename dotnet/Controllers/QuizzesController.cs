using Backend.Models.DTOs;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Backend.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// API pour gérer les Quiz
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public class QuizzesController : ControllerBase
{
    private readonly IQuizService _quizService;
    private readonly IDailyScoreService _dailyScore;

    private readonly IAdminAuditService? _audit;

    public QuizzesController(IQuizService quizService, IDailyScoreService dailyScore, IAdminAuditService? audit = null)
    {
        _quizService = quizService;
        _dailyScore = dailyScore;
        _audit = audit;
    }

    /// <summary>Lot 9.7a (18.3) : publication, dépublication et suppression par l'admin journalisées.</summary>
    private Task AuditAsync(string action, int id, object after) =>
        _audit == null ? Task.CompletedTask : this.AuditAsync(_audit, action, "Quiz", id, after: after);

    /// <summary>
    /// Récupère tous les quiz avec pagination
    /// </summary>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<QuizDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizDto>>> GetAllQuizzes([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var quizzes = await _quizService.GetAllQuizzesAsync(page, pageSize);
        return Ok(quizzes);
    }

    /// <summary>
    /// Récupère un quiz par son ID
    /// </summary>
    [HttpGet("{id}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(QuizDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<QuizDto>> GetQuizById(int id)
    {
        int? viewer = null;
        if (User.Identity?.IsAuthenticated == true) { try { viewer = User.GetUserId(); } catch { viewer = null; } }
        var quiz = await _quizService.GetQuizByIdAsync(id, viewer);
        if (quiz == null)
            return NotFound(new { message = "Quiz not found" });
        if (viewer is int v && !await CanUseExamQuizAsync(id, v))
            return ExamAccessRequired();

        return Ok(quiz);
    }

    /// <summary>
    /// Récupère les quiz filtrés
    /// </summary>
    [HttpPost("filter")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<QuizDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizDto>>> SearchQuizzes([FromBody] QuizSearchFilterDto filter)
    {
        var quizzes = await _quizService.GetQuizzesAsync(filter);
        return Ok(quizzes);
    }

    /// <summary>
    /// Récupère les quiz par sujet
    /// </summary>
    [HttpGet("by-subject/{subject}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<QuizDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizDto>>> GetQuizzesBySubject(string subject, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var quizzes = await _quizService.GetQuizzesBySubjectAsync(subject, page, pageSize);
        return Ok(quizzes);
    }

    /// <summary>
    /// Récupère les quiz par difficulté
    /// </summary>
    [HttpGet("by-difficulty/{difficulty}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<QuizDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizDto>>> GetQuizzesByDifficulty(string difficulty, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var quizzes = await _quizService.GetQuizzesByDifficultyAsync(difficulty, page, pageSize);
        return Ok(quizzes);
    }

    /// <summary>
    /// Recherche des quiz
    /// </summary>
    [HttpGet("search")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<QuizDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizDto>>> SearchQuizzes([FromQuery] string q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var quizzes = await _quizService.SearchQuizzesAsync(q, page, pageSize);
        return Ok(quizzes);
    }

    /// <summary>
    /// Récupère les quiz publiés
    /// </summary>
    [HttpGet("published")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<QuizDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizDto>>> GetPublishedQuizzes([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        // Route accessible anonymement : un visiteur non connecté ne doit voir
        // aucun quiz généré par IA (pas de propriétaire à qui les rattacher),
        // seulement les quiz admin, universellement partagés.
        var callerId = GetUserId();
        int? viewerUserId = callerId == 0 ? null : callerId;

        var quizzes = await _quizService.GetPublishedQuizzesAsync(page, pageSize, viewerUserId);
        return Ok(quizzes);
    }

    /// <summary>
    /// Génère un quiz d'entraînement personnalisé par IA pour l'utilisateur
    /// courant (matière la plus faible si non précisée).
    /// </summary>
    [HttpPost("me/generate")]
    [ProducesResponseType(typeof(QuizDto), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<QuizDto>> GenerateQuizForMe([FromBody] GenerateQuizRequestDto? request)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        // Lot 9.7b (18.17) : quiz généré par WinAI = droit
        // ai.feature.adaptive_quiz, débité sur le budget au coût réel
        // (en-tête X-WinAI-Tokens relevé par IFastApiClient).
        // Atelier WinAI : sources choisies, contrôlées et traduites AVANT la réserve de quota.
        Backend.Services.WinAi.ResolvedSources? resolved = null;
        GenerationSources? sources = null;
        if (request?.Sources is { Count: > 0 })
        {
            try
            {
                var sourceService = HttpContext.RequestServices.GetRequiredService<Backend.Services.WinAi.IWinAiSourceService>();
                resolved = await sourceService.ResolveAsync(userId, Backend.Extensions.ClaimsPrincipalExtensions.IsAdmin(User),
                    request.Sources.Select(x => new Backend.Services.WinAi.SourceRef(x.Type, x.Id)).ToList(), HttpContext.RequestAborted);
                sources = new GenerationSources { Filter = resolved.Filter, Context = resolved.ContextText };
            }
            catch (Backend.Services.WinAi.WinAiSourceException e)
            {
                return StatusCode(e.Status, new { success = false, error = e.Message, code = e.Code, message = e.Message });
            }
        }

        var gate = HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>();
        var ticket = await gate.BeginAsync(userId, Backend.Services.Entitlements.EntitlementCatalog.AiAdaptiveQuiz, HttpContext.RequestAborted);
        if (!ticket.Allowed) return (ActionResult)ticket.Refusal!;
        var served = false;
        try
        {
            var quiz = await _quizService.GenerateAIQuizAsync(userId, request?.Subject, request?.Topic, request?.Difficulty, sources);
            served = true;
            if (resolved != null && sources?.Citations is { } cits)
                quiz.Sources = resolved.MapCitations(cits);
            return Ok(quiz);
        }
        catch (ArgumentException ex)
        {
            // Pas assez de données pour choisir une matière (nouvel utilisateur) :
            // cas normal côté client, pas une panne  400, pas 503.
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            // Échec réel de la génération IA (DeepSeek indisponible/vide) : vraie panne.
            return StatusCode(503, new { message = ex.Message });
        }
        finally
        {
            await gate.CompleteAsync(ticket, served);
        }
    }

    /// <summary>
    /// Soumet les réponses d'un quiz et obtient les résultats évalués
    /// </summary>
    [HttpPost("{quizId}/submit")]
    [ProducesResponseType(typeof(QuizResultResponseDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<QuizResultResponseDto>> SubmitQuizAttempt(int quizId, [FromBody] SubmitQuizAttemptRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            // Récupérer l'ID utilisateur depuis le token (à implémenter selon votre système d'auth)
            var userId = GetUserId();
            if (userId == 0)
                return Unauthorized(new { message = "User not authenticated" });

            if (!await CanUseExamQuizAsync(quizId, userId))
                return ExamAccessRequired();
            var result = await _quizService.SubmitQuizAttemptAsync(quizId, userId, request);
            try { await _dailyScore.UpsertDailyScoreAsync(userId, (decimal)result.Score); } catch { /* best-effort */ }
            return Ok(result);
        }
        catch (CourseExamPausedException paused)
        {
            // 423 : l'écran affiche la pause et les propositions de WinAI
            // (GET /api/courses/{courseId}/play/exams/{quizId}/retake).
            return StatusCode(StatusCodes.Status423Locked, new
            {
                code = "exam_paused",
                message = paused.Message,
                lockedUntil = paused.LockedUntil,
                courseId = paused.CourseId,
            });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Quiz not found" });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Récupère les résultats d'une tentative de quiz
    /// </summary>
    [HttpGet("attempts/{attemptId}")]
    [ProducesResponseType(typeof(QuizAttemptDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<QuizAttemptDto>> GetQuizAttempt(int attemptId)
    {
        var attempt = await _quizService.GetQuizAttemptAsync(attemptId);
        // La tentative d'un autre élève répond comme une tentative inexistante :
        // seuls son auteur et l'administration la lisent (score, temps, réussite).
        if (attempt == null || (attempt.UserId != GetUserId() && !User.IsInRole("admin")))
            return NotFound(new { message = "Quiz attempt not found" });

        return Ok(attempt);
    }

    /// <summary>
    /// Récupère les tentatives d'un utilisateur pour un quiz spécifique
    /// </summary>
    [HttpGet("{quizId}/user-attempts")]
    [ProducesResponseType(typeof(IEnumerable<QuizAttemptDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizAttemptDto>>> GetUserQuizAttempts(int quizId)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var attempts = await _quizService.GetUserQuizAttemptsAsync(userId, quizId);
        return Ok(attempts);
    }

    /// <summary>
    /// Récupère toutes les tentatives de quiz d'un utilisateur
    /// </summary>
    [HttpGet("me/attempts")]
    [ProducesResponseType(typeof(IEnumerable<QuizAttemptDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizAttemptDto>>> GetMyQuizAttempts([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var attempts = await _quizService.GetUserAllQuizAttemptsAsync(userId, page, pageSize);
        return Ok(attempts);
    }

    /// <summary>
    /// Audit des accès du 28/11/2026 : un quiz tiré d'une épreuve payante
    /// (ExamId) reprend les énoncés du PDF, et sa soumission renvoie le
    /// corrigé. Il se lisait et se soumettait sans achat. Accès : admin,
    /// épreuve gratuite ou couverte (achat, abonnement, auteur), auteur du
    /// quiz, ou élève à qui il a été donné (devoir d'établissement dans un de
    /// ses groupes, examen blanc de son établissement, devoir de sa classe).
    /// Les autres quiz gardent les contrôles existants.
    /// </summary>
    private async Task<bool> CanUseExamQuizAsync(int quizId, int userId)
    {
        var services = HttpContext.RequestServices;
        var db = services.GetRequiredService<Backend.Data.ApplicationDbContext>();
        var quiz = await db.Quizzes.AsNoTracking().Where(q => q.Id == quizId)
            .Select(q => new { q.ExamId, q.CreatedByUserId }).FirstOrDefaultAsync();
        if (quiz == null) return true;
        if (Backend.Extensions.ClaimsPrincipalExtensions.IsAdmin(User) || quiz.CreatedByUserId == userId) return true;

        // Quiz d'une formation (examen final ou quiz de leçon hors aperçu) :
        // formation gratuite, instructeur, ou inscription active.
        var courseIds = await db.Courses.AsNoTracking().Where(c => c.FinalExamQuizId == quizId).Select(c => c.Id)
            .Union(db.CourseLessons.AsNoTracking().Where(l => l.QuizId == quizId && !l.IsPreview).Select(l => l.CourseId))
            .ToListAsync();
        if (courseIds.Count > 0)
            return await db.Courses.AnyAsync(c => courseIds.Contains(c.Id) && (c.IsFree || c.Price <= 0 || c.InstructorId == userId))
                || await db.CourseEnrollments.AnyAsync(e => courseIds.Contains(e.CourseId) && e.UserId == userId && e.IsActive);

        if (quiz.ExamId is not int examId) return true;

        var subjectId = await db.Exams.AsNoTracking().Where(e => e.Id == examId).Select(e => e.SubjectId).FirstOrDefaultAsync();
        if (subjectId is int sid)
        {
            var subject = await db.Subjects.FirstOrDefaultAsync(s => s.Id == sid);
            if (subject == null || subject.Price <= 0
                || await services.GetRequiredService<IContentAccessService>().HasPaidContentAccessAsync(userId, subject, false))
                return true;
        }
        else return true; // épreuve sans sujet : jamais vendue

        // Celui qui a donné le quiz (devoir, examen blanc, devoir de classe) le prévisualise.
        if (await db.InstitutionHomework.AnyAsync(h => h.QuizId == quizId && h.CreatedByUserId == userId)
            || await db.InstitutionMockExams.AnyAsync(m => m.QuizId == quizId && m.CreatedByUserId == userId)
            || await db.Assignments.AnyAsync(a => a.QuizId == quizId && a.TeacherId == userId))
            return true;
        if (await db.InstitutionHomework.AnyAsync(h => h.QuizId == quizId
                && db.StudyGroupMembers.Any(m => m.StudyGroupId == h.StudyGroupId && m.UserId == userId)))
            return true;
        if (await db.InstitutionMockExams.AnyAsync(m => m.QuizId == quizId
                && db.InstitutionStudents.Any(s => s.InstitutionId == m.InstitutionId && s.StudentId == userId && s.IsActive)))
            return true;
        return await db.Assignments.AnyAsync(a => a.QuizId == quizId
                && db.TeacherClassStudents.Any(cs => cs.TeacherClassId == a.TeacherClassId && cs.StudentId == userId));
    }

    private ObjectResult ExamAccessRequired() => StatusCode(403, new
    {
        code = "exam_access_required",
        error = "exam_access_required",
        message = "Achetez cette épreuve ou un abonnement qui la couvre pour lancer l'évaluation.",
    });

    /// <summary>
    /// « Mode évaluation » : récupère le quiz chronométré rattaché à cette
    /// épreuve précise, généré à partir du contenu réel du PDF s'il n'existe
    /// pas encore. Les tentatives suivantes réutilisent le même quiz.
    /// </summary>
    [HttpPost("exam/{examId}")]
    [ProducesResponseType(typeof(QuizDto), 200)]
    [ProducesResponseType(404)]
    [ProducesResponseType(422)]
    public async Task<ActionResult<QuizDto>> GetOrCreateExamQuiz(int examId)
    {
        // Décision de Georges (25/11/2026) : il faut avoir accès à l'épreuve (gratuite, achetée, couverte
        // par un abonnement, ou auteur) ; une NOUVELLE génération est facturée en jetons dans la consommation
        // WinAI de l'utilisateur, un quiz déjà créé et tenté ne coûte rien. Avant : aucun contrôle ni débit.
        var services = HttpContext.RequestServices;
        var db = services.GetRequiredService<Backend.Data.ApplicationDbContext>();
        var userId = User.GetUserId();
        var isAdmin = Backend.Extensions.ClaimsPrincipalExtensions.IsAdmin(User);

        var exam = await db.Exams.AsNoTracking().Where(e => e.Id == examId && !e.IsDeleted)
            .Select(e => new { e.Id, e.SubjectId }).FirstOrDefaultAsync();
        if (exam == null) return NotFound(new { message = "Épreuve introuvable." });
        if (exam.SubjectId is int subjectId && !isAdmin)
        {
            var subject = await db.Subjects.FirstOrDefaultAsync(s => s.Id == subjectId);
            var acces = subject == null || subject.Price <= 0
                || await services.GetRequiredService<IContentAccessService>().HasPaidContentAccessAsync(userId, subject, isAdmin);
            if (!acces)
                return StatusCode(403, new { code = "exam_access_required", error = "exam_access_required",
                    message = "Achetez cette épreuve ou un abonnement qui la couvre pour lancer l'évaluation." });
        }

        Backend.Services.Entitlements.AiFeatureTicket? ticket = null;
        var fastApi = services.GetRequiredService<IFastApiClient>();
        if (await _quizService.ExamQuizNeedsGenerationAsync(examId))
        {
            var gate = services.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>();
            ticket = await gate.BeginIncludedAsync(userId, "exam-quiz", HttpContext.RequestAborted);
            if (!ticket.Allowed) return (ActionResult)ticket.Refusal!;
            fastApi.ConsumeWinAiTokens(); // repart de zéro : seuls les jetons de cette génération sont facturés
        }

        var tokens = 0;
        try
        {
            var quiz = await _quizService.GetOrCreateExamQuizAsync(examId);
            return Ok(quiz);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { message = ex.Message });
        }
        finally
        {
            if (ticket != null)
            {
                tokens = fastApi.ConsumeWinAiTokens();
                // Jetons réellement consommés par WinAI ; aucun (échec, quiz existant renvoyé) : réserve rendue.
                await services.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>()
                    .CompleteAsync(ticket, served: tokens > 0, observedTokens: tokens);
            }
        }
    }

    /// <summary>
    /// Crée un nouveau quiz (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPost]
    [ProducesResponseType(typeof(QuizDto), 201)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<QuizDto>> CreateQuiz([FromBody] CreateQuizRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var quiz = await _quizService.CreateQuizAsync(request);
        return CreatedAtAction(nameof(GetQuizById), new { id = quiz.Id }, quiz);
    }

    /// <summary>
    /// Met à jour un quiz (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(QuizDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<QuizDto>> UpdateQuiz(int id, [FromBody] UpdateQuizRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            var quiz = await _quizService.UpdateQuizAsync(id, request);
            return Ok(quiz);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Quiz not found" });
        }
    }

    /// <summary>
    /// Publie un quiz (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPost("{id}/publish")]
    [ProducesResponseType(typeof(QuizDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<QuizDto>> PublishQuiz(int id)
    {
        try
        {
            var quiz = await _quizService.PublishQuizAsync(id);
            await AuditAsync(Backend.Models.Entities.AdminAuditActions.LearningPublished, id, new { isPublished = true });
            return Ok(quiz);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Quiz not found" });
        }
    }

    /// <summary>
    /// Dépublie un quiz (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPost("{id}/unpublish")]
    [ProducesResponseType(typeof(QuizDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<QuizDto>> UnpublishQuiz(int id)
    {
        try
        {
            var quiz = await _quizService.UnpublishQuizAsync(id);
            await AuditAsync(Backend.Models.Entities.AdminAuditActions.LearningPublished, id, new { isPublished = false });
            return Ok(quiz);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Quiz not found" });
        }
    }

    /// <summary>
    /// Supprime un quiz (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpDelete("{id}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> DeleteQuiz(int id)
    {
        var result = await _quizService.DeleteQuizAsync(id);
        if (!result)
            return NotFound(new { message = "Quiz not found" });
        await AuditAsync(Backend.Models.Entities.AdminAuditActions.CatalogItemDeleted, id, new { deleted = true });

        return NoContent();
    }

    /// <summary>
    /// Récupère les statistiques d'un quiz
    /// </summary>
    [HttpGet("{id}/stats")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(object), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<object>> GetQuizStats(int id)
    {
        try
        {
            var stats = await _quizService.GetQuizStatsAsync(id);
            return Ok(stats);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Quiz not found" });
        }
    }

    /// <summary>
    /// Récupère le score moyen d'un quiz
    /// </summary>
    [HttpGet("{id}/average-score")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(double), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<double>> GetQuizAverageScore(int id)
    {
        try
        {
            var averageScore = await _quizService.GetQuizAverageScoreAsync(id);
            return Ok(new { averageScore });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Quiz not found" });
        }
    }

    /// <summary>
    /// Quiz IA générés par l'utilisateur courant, actifs par défaut (ou
    /// masqués si includeHidden=true)  alimente l'onglet Actives/Masquées de
    /// QuizHistoryTable.
    /// </summary>
    [HttpGet("me/generated")]
    [ProducesResponseType(typeof(IEnumerable<QuizDto>), 200)]
    public async Task<ActionResult<IEnumerable<QuizDto>>> GetMyGeneratedQuizzes([FromQuery] bool includeHidden = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var quizzes = await _quizService.GetMyGeneratedQuizzesAsync(userId, includeHidden, page, pageSize);
        return Ok(quizzes);
    }

    /// <summary>Masque un quiz IA de la liste active, sans toucher à ses statistiques.</summary>
    [HttpPost("{id}/hide")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> HideQuiz(int id) => await SetQuizHidden(id, true);

    /// <summary>Restaure un quiz IA masqué dans la liste active.</summary>
    [HttpPost("{id}/unhide")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> UnhideQuiz(int id) => await SetQuizHidden(id, false);

    private async Task<IActionResult> SetQuizHidden(int id, bool hide)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        try
        {
            await _quizService.HideQuizAsync(userId, id, hide);
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
    }

    /// <summary>Signalement libre de l'élève sur un quiz IA ("trop facile", "hors-sujet"...).</summary>
    [HttpPost("{id}/feedback")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SetQuizFeedback(int id, [FromBody] QuizFeedbackRequestDto request)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        try
        {
            await _quizService.SetQuizDifficultyFeedbackAsync(userId, id, request.Feedback ?? "");
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
    }

    /// <summary>Supprime définitivement un quiz IA généré par l'utilisateur courant.</summary>
    [HttpDelete("{id}/me")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> DeleteMyQuiz(int id)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        try
        {
            await _quizService.DeleteMyQuizAsync(userId, id);
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
    }

    /// <summary>
    /// Supprime une tentative de l'utilisateur courant (tableau « Historique de
    /// vos tentatives »). 409 si elle répond à un devoir de classe.
    /// </summary>
    [HttpDelete("me/attempts/{attemptId:int}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public async Task<IActionResult> DeleteMyAttempt(int attemptId)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        try
        {
            await _quizService.DeleteMyAttemptAsync(userId, attemptId);
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Vide l'historique des tentatives de l'utilisateur courant, hors devoirs
    /// de classe (conservés pour la correction du professeur).
    /// </summary>
    [HttpDelete("me/attempts")]
    [ProducesResponseType(200)]
    public async Task<IActionResult> ClearMyAttempts()
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var deleted = await _quizService.ClearMyAttemptsAsync(userId);
        return Ok(new { deleted });
    }

    /// <summary>Supprime définitivement les quiz déjà masqués de l'utilisateur courant.</summary>
    [HttpDelete("me/history")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> ClearMyQuizHistory()
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        await _quizService.ClearMyQuizHistoryAsync(userId);
        return NoContent();
    }

    private int GetUserId()
    {
        // ⚠ Correctif : l'ancienne version lisait FindFirst("sub"), or ASP.NET Core
        // remappe "sub" vers ClaimTypes.NameIdentifier à la validation du JWT.
        // Le claim était donc toujours introuvable → 0 → 401, y compris avec un
        // token parfaitement valide (d'où les boucles de refresh inutiles côté
        // frontend). L'extension partagée essaie user_id, NameIdentifier puis sub.
        try
        {
            return User.GetUserId();
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
