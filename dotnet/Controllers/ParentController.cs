using System;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Services;
using Backend.Extensions;
using Backend.Models.DTOs;
using Backend.Models.Entities;

using Backend.Utils;

namespace Backend.Controllers;

public record AddChildRequest(string Email);

/// <summary>
/// Controller pour les fonctionnalités des parents
/// </summary>
[ApiController]
[Route("api/parent")]
[Produces("application/json")]
// Module 20 : application de la politique "ParentOnly", jusqu'ici déclarée
// sans usage. Toutes les routes de ce contrôleur portent sur les enfants
// rattachés au compte parent.
[Authorize(Policy = "ParentOnly")]
public class ParentController : ControllerBase
{
    private readonly IParentService _parentService;
    private readonly ILogger<ParentController> _logger;
    private readonly ApplicationDbContext _db;
    private readonly IHttpClientFactory _httpClientFactory;

    public ParentController(IParentService parentService, ILogger<ParentController> logger, ApplicationDbContext db, IHttpClientFactory httpClientFactory)
    {
        _parentService = parentService;
        _logger = logger;
        _db = db;
        _httpClientFactory = httpClientFactory;
    }

    /// <summary>
    /// Récupère les statistiques de l'enfant
    /// </summary>
    /// <param name="parentId">ID du parent</param>
    /// <param name="childId">ID de l'enfant</param>
    /// <returns>Statistiques de l'enfant</returns>
    [HttpGet("children/{childId:entityref}/stats")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetChildStats([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        try
        {
            var parentId = User.GetUserId();
            var linked = await _db.ParentStudentLinks.AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
            if (!linked) return Forbid();

            var now = DateTime.UtcNow;
            var weekStart = now.AddDays(-(int)now.DayOfWeek);

            var downloadsThisWeek = await _db.DownloadHistories
                .CountAsync(d => d.UserId == childId && d.CreatedAt >= weekStart);

            var quizzesThisWeek = await _db.QuizAttempts
                .CountAsync(a => a.UserId == childId && a.CompletedAt >= weekStart);

            var avgScore = await _db.QuizAttempts
                .Where(a => a.UserId == childId && a.CompletedAt >= now.AddDays(-30))
                .AverageAsync(a => (double?)a.Score); // null sans quiz : champ omis, pas un 0 trompeur

            // Conversations WinAI actives cette semaine (table partagée avec le
            // chatbot Python, voir Conversation.cs)  remplace le 0 codé en dur
            // qui rendait cette statistique toujours nulle quelle que soit
            // l'activité réelle de l'enfant.
            var aiSessionsThisWeek = await _db.Conversations
                .CountAsync(c => c.UserId == childId && !c.IsDeleted && c.LastMessageAt >= weekStart);

            // Série, sessions et inactivité : mêmes règles que le tableau de bord de
            // l'élève (UsersController) : un quiz terminé, une session d'étude ou un
            // téléchargement font un jour actif. Sans ces champs, la vue parent
            // affichait toujours 0 jour consécutif et 0 session.
            var today = now.Date;
            var since = today.AddDays(-180);
            var activeDates = new HashSet<DateTime>();
            foreach (var d in await _db.QuizAttempts.Where(q => q.UserId == childId && q.CompletedAt >= since).Select(q => q.CompletedAt.Date).ToListAsync()) activeDates.Add(d);
            foreach (var d in await _db.StudySessions.Where(x => x.UserId == childId && x.CreatedAt >= since).Select(x => x.CreatedAt.Date).ToListAsync()) activeDates.Add(d);
            foreach (var d in await _db.DownloadHistories.Where(x => x.UserId == childId && x.CreatedAt >= since).Select(x => x.CreatedAt.Date).ToListAsync()) activeDates.Add(d);
            var currentStreak = 0;
            var cursor = activeDates.Contains(today) ? today : today.AddDays(-1);
            while (activeDates.Contains(cursor)) { currentStreak++; cursor = cursor.AddDays(-1); }
            var inactivityDays = activeDates.Count == 0 ? 0 : (int)(today - activeDates.Max()).TotalDays;
            var totalSessions = await _db.StudySessions.CountAsync(x => x.UserId == childId);

            return Ok(new
            {
                downloadsThisWeek,
                quizzesThisWeek,
                // Pourcentage (moyenne des scores de quiz sur 30 jours), pas une note sur 20.
                averageScore = avgScore.HasValue ? Math.Round(avgScore.Value, 1) : (double?)null,
                aiSessionsThisWeek,
                currentStreak,
                inactivityDays,
                totalSessions,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting child stats");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Score moyen par matière (30 derniers jours) et dernier quiz complété,
    /// pour l'onglet "Résultats" du détail enfant côté app mobile  jusqu'ici
    /// entièrement simulé côté client (données codées en dur affichées comme
    /// si elles étaient réelles pour n'importe quel enfant).
    /// </summary>
    [HttpGet("children/{childId:entityref}/subject-scores")]
    public async Task<IActionResult> GetChildSubjectScores([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        try
        {
            var parentId = User.GetUserId();
            var linked = await _db.ParentStudentLinks.AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
            if (!linked) return Forbid();

            var cutoff = DateTime.UtcNow.AddDays(-30);

            var bySubject = await _db.DailyScores
                .AsNoTracking()
                .Where(s => s.UserId == childId && s.CreatedAt >= cutoff && s.SubjectId != null)
                .GroupBy(s => s.SubjectId)
                .Select(g => new
                {
                    SubjectId = g.Key!.Value,
                    // Moyenne pondérée par le nombre de quiz de chaque jour, pas une
                    // simple moyenne de moyennes journalières.
                    AverageScore = g.Sum(s => s.AverageScore * s.QuizCount) / g.Sum(s => s.QuizCount),
                })
                .ToListAsync();

            var subjectIds = bySubject.Select(b => b.SubjectId).ToList();
            var subjectTitles = await _db.Subjects.AsNoTracking()
                .Where(s => subjectIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Title);

            var subjects = bySubject
                .Select(b => new
                {
                    subjectId = b.SubjectId,
                    subjectTitle = subjectTitles.TryGetValue(b.SubjectId, out var t) ? t : "Matière",
                    averageScore = Math.Round(b.AverageScore, 1),
                })
                .OrderByDescending(s => s.averageScore)
                .ToList();

            var lastAttempt = await (
                from a in _db.QuizAttempts
                join q in _db.Quizzes on a.QuizId equals q.Id
                where a.UserId == childId
                orderby a.CompletedAt descending
                select new { q.Title, a.Score, a.CorrectAnswers, q.QuestionCount }
            ).AsNoTracking().FirstOrDefaultAsync();

            return Ok(new
            {
                data = new
                {
                    subjects,
                    lastQuiz = lastAttempt == null ? null : new
                    {
                        title = lastAttempt.Title,
                        scorePercent = Math.Round(lastAttempt.Score, 0),
                        // Bonnes réponses / questions seulement si elles concordent avec le score : les tentatives
                        // d'avant le 27/11/2026 n'enregistraient pas CorrectAnswers (0), et QuestionCount est le
                        // nombre prévu du quiz, pas toujours celui des questions notées. Sinon null (champ omis).
                        correctAnswers = CountsMatch(lastAttempt.CorrectAnswers, lastAttempt.QuestionCount, lastAttempt.Score) ? lastAttempt.CorrectAnswers : (int?)null,
                        totalQuestions = CountsMatch(lastAttempt.CorrectAnswers, lastAttempt.QuestionCount, lastAttempt.Score) ? lastAttempt.QuestionCount : (int?)null,
                    },
                },
                success = true,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting child subject scores");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    private static bool CountsMatch(int correct, int total, decimal scorePercent) =>
        total > 0 && correct >= 0 && correct <= total && Math.Abs(correct * 100m / total - scorePercent) <= 1m;

    /// <summary>
    /// Récupère les activités récentes de l'enfant
    /// </summary>
    /// <param name="parentId">ID du parent</param>
    /// <param name="childId">ID de l'enfant</param>
    /// <param name="limit">Limite de résultats</param>
    /// <returns>Activités récentes</returns>
    [HttpGet("activities/recent")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetRecentActivities([FromQuery] int? childId, [FromQuery] int limit = 10)
    {
        try
        {
            var parentId = User.GetUserId();
            // If no childId specified, pick the first linked child
            var resolvedChildId = childId ?? await _db.ParentStudentLinks
                .Where(l => l.ParentId == parentId && l.Status == "accepted")
                .Select(l => (int?)l.StudentId)
                .FirstOrDefaultAsync() ?? 0;
            // Audit des accès du 28/11/2026 : childId partait au service sans contrôle du lien.
            if (resolvedChildId == 0) return Ok(new { data = Array.Empty<object>(), success = true });
            if (!await _db.ParentStudentLinks.AnyAsync(l => l.ParentId == parentId && l.StudentId == resolvedChildId && l.Status == "accepted"))
                return StatusCode(403, new { success = false, code = "enfant_non_lie", error = "Cet enfant n'est pas lié à votre compte.", message = "Cet enfant n'est pas lié à votre compte." });
            var activities = await _parentService.GetChildActivitiesAsync(parentId, resolvedChildId, limit);
            return Ok(new { data = activities, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting recent activities");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les paiements à venir
    /// </summary>
    /// <param name="parentId">ID du parent</param>
    /// <returns>Paiements à venir</returns>
    [HttpGet("payments/upcoming")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUpcomingPayments()
    {
        try
        {
            var parentId = User.GetUserId();
            var payments = await _parentService.GetUpcomingPaymentsAsync(parentId);
            return Ok(new { data = payments, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting upcoming payments");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les événements à venir
    /// </summary>
    /// <param name="parentId">ID du parent</param>
    /// <param name="limit">Limite de résultats</param>
    /// <returns>Événements à venir</returns>
    [HttpGet("events/upcoming")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetUpcomingEvents([FromQuery] int limit = 10)
    {
        try
        {
            var parentId = User.GetUserId();
            var events = await _parentService.GetUpcomingEventsAsync(parentId, limit);
            return Ok(new { data = events, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting upcoming events");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les quizzes de l'enfant
    /// </summary>
    /// <param name="parentId">ID du parent</param>
    /// <param name="childId">ID de l'enfant</param>
    /// <param name="limit">Limite de résultats</param>
    /// <returns>Quizzes de l'enfant</returns>
    [HttpGet("quizzes/available")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetAvailableQuizzes([FromQuery] int? childId, [FromQuery] int limit = 10)
    {
        try
        {
            var parentId = User.GetUserId();
            var resolvedChildId = childId ?? await _db.ParentStudentLinks
                .Where(l => l.ParentId == parentId && l.Status == "accepted")
                .Select(l => (int?)l.StudentId)
                .FirstOrDefaultAsync() ?? 0;
            // Audit des accès du 28/11/2026 : childId partait au service sans contrôle du lien.
            if (resolvedChildId == 0) return Ok(new { data = Array.Empty<object>(), success = true });
            if (!await _db.ParentStudentLinks.AnyAsync(l => l.ParentId == parentId && l.StudentId == resolvedChildId && l.Status == "accepted"))
                return StatusCode(403, new { success = false, code = "enfant_non_lie", error = "Cet enfant n'est pas lié à votre compte.", message = "Cet enfant n'est pas lié à votre compte." });
            var quizzes = await _parentService.GetChildQuizzesAsync(parentId, resolvedChildId, limit);
            return Ok(new { data = quizzes, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting available quizzes");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les révisions de l'enfant
    /// </summary>
    /// <param name="parentId">ID du parent</param>
    /// <param name="childId">ID de l'enfant</param>
    /// <param name="limit">Limite de résultats</param>
    /// <returns>Révisions de l'enfant</returns>
    [HttpGet("revisions/available")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetAvailableRevisions([FromQuery] int? childId, [FromQuery] int limit = 10)
    {
        try
        {
            var parentId = User.GetUserId();
            var resolvedChildId = childId ?? await _db.ParentStudentLinks
                .Where(l => l.ParentId == parentId && l.Status == "accepted")
                .Select(l => (int?)l.StudentId)
                .FirstOrDefaultAsync() ?? 0;
            // Audit des accès du 28/11/2026 : childId partait au service sans contrôle du lien.
            if (resolvedChildId == 0) return Ok(new { data = Array.Empty<object>(), success = true });
            if (!await _db.ParentStudentLinks.AnyAsync(l => l.ParentId == parentId && l.StudentId == resolvedChildId && l.Status == "accepted"))
                return StatusCode(403, new { success = false, code = "enfant_non_lie", error = "Cet enfant n'est pas lié à votre compte.", message = "Cet enfant n'est pas lié à votre compte." });
            var revisions = await _parentService.GetChildRevisionsAsync(parentId, resolvedChildId, limit);
            return Ok(new { data = revisions, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting available revisions");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère le profil du parent
    /// </summary>
    [HttpGet("profile")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetProfile()
    {
        try
        {
            var parentId = User.GetUserId();
            var profile = await _parentService.GetParentProfileAsync(parentId);
            return Ok(new { data = profile, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting parent profile");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les objectifs d'un enfant
    /// </summary>
    [HttpGet("children/{childId:entityref}/goals")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetChildGoals([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        try
        {
            var parentId = User.GetUserId();

            // Ce endpoint expose désormais aussi les propositions Pending (voir
            // GoalsController) : le lien accepted devient une vraie vérification
            // d'accès, pas juste une formalité comme lorsqu'il ne renvoyait que
            // des objectifs déjà Active.
            var linked = await _db.ParentStudentLinks.AnyAsync(l =>
                l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
            if (!linked)
                return StatusCode(403, new { success = false, error = "Cet enfant n'est pas lié à votre compte." });

            var goals = await _parentService.GetChildGoalsAsync(parentId, childId);
            return Ok(new { data = goals, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting child goals");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les enfants du parent via la table ParentStudentLinks
    /// </summary>
    [HttpGet("children")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetChildren()
    {
        try
        {
            var parentId = User.GetUserId();
            var children = await (
                from l in _db.ParentStudentLinks
                where l.ParentId == parentId && l.Status == "accepted"
                join inst in _db.Institutions on l.Student!.InstitutionId equals inst.Id into instJoin
                from inst in instJoin.DefaultIfEmpty()
                select new
                {
                    id         = l.StudentId,
                    publicId   = l.Student != null ? (Guid?)l.Student.PublicId : null, // plan UUID, lot 2b-2
                    firstName  = l.Student != null ? l.Student.FirstName : null,
                    lastName   = l.Student != null ? l.Student.LastName  : null,
                    email      = l.Student != null ? l.Student.Email     : null,
                    level      = l.Student != null ? l.Student.Level     : null,
                    avatarUrl  = l.Student != null ? l.Student.AvatarUrl : null,
                    // Renseigné seulement pour les élèves rattachés à une
                    // Institution formelle (réseau B2B)  pas de champ
                    // "établissement" en texte libre pour les autres, donc
                    // reste légitimement null pour la majorité des comptes.
                    schoolName = inst != null ? inst.Name : null,
                    linkedAt   = l.CreatedAt
                })
                .ToListAsync();

            return Ok(children);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting children for parent");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les analytiques d'un enfant  vérifie que l'enfant appartient bien au parent
    /// </summary>
    [HttpGet("analytics/{childId:entityref}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetChildAnalytics([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        try
        {
            var parentId = User.GetUserId();

            var linked = await _db.ParentStudentLinks
                .AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");

            if (!linked)
                return StatusCode(403, new { success = false, error = "Accès refusé : cet enfant n'est pas lié à votre compte" });

            var stats = await _parentService.GetChildStatsAsync(parentId, childId);
            return Ok(new { data = stats, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting child analytics");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les messages reçus par le parent (messagerie directe)
    /// </summary>
    [HttpGet("messages")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> GetMessages([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        try
        {
            var parentId = User.GetUserId();
            if (page < 1) page = 1;
            if (pageSize < 1 || pageSize > 100) pageSize = 20;

            var messages = await _db.DirectMessages
                .Where(m => m.ToUserId == parentId)
                .OrderByDescending(m => m.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(m => new
                {
                    m.Id,
                    m.Content,
                    m.IsRead,
                    m.CreatedAt,
                    m.ReadAt,
                    from = m.From == null ? null : new
                    {
                        id        = m.FromUserId,
                        firstName = m.From.FirstName,
                        lastName  = m.From.LastName,
                        avatarUrl = m.From.AvatarUrl
                    }
                })
                .ToListAsync();

            var unreadCount = await _db.DirectMessages
                .CountAsync(m => m.ToUserId == parentId && !m.IsRead);

            return Ok(new { data = messages, unreadCount, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting messages for parent");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// GET /api/parent/children-insights
    /// Proxy → Python /api/parent/children-insights  Comparaison inter-enfants
    /// </summary>
    [HttpGet("children-insights")]
    public async Task<IActionResult> GetChildrenInsights([FromQuery] string childIds, CancellationToken ct)
    {
        var httpClient = _httpClientFactory.CreateClient("FastApiClient");
        using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/parent/children-insights?child_ids={Uri.EscapeDataString(childIds ?? "")}");
        var auth = HttpContext.Request.Headers["Authorization"].ToString();
        if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
        var res = await httpClient.SendAsync(req, ct);
        var content = await res.Content.ReadAsStringAsync(ct);
        // Rediffuser le vrai code HTTP de Python (ex. 403 si l'enfant n'est
        // pas lié à l'appelant) plutôt qu'un 200 systématique, qui masquait
        // toute erreur renvoyée par le service Python derrière une réponse
        // "réussie" en apparence.
        return new ContentResult { Content = content, ContentType = "application/json", StatusCode = (int)res.StatusCode };
    }

    /// <summary>GET /api/parent/settings : réglages du parent (rapport hebdomadaire, comparaison des enfants).</summary>
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings()
    {
        var parent = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == User.GetUserId());
        return parent == null ? NotFound(new { message = "Parent not found" }) : Ok(new { settings = SettingsView(parent) });
    }

    private static object SettingsView(User parent) => new
    {
        weeklyReport = parent.ParentWeeklyReport,
        childrenComparison = parent.ParentChildrenComparison,
    };

    /// <summary>
    /// PUT /api/parent/settings
    /// Mise à jour des préférences du parent (rapport hebdomadaire, comparaison enfants…)
    /// </summary>
    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings([FromBody] ParentSettingsDto settings)
    {
        try
        {
            var parentId = User.GetUserId();
            var parent = await _db.Users.FindAsync(parentId);
            if (parent == null) return NotFound(new { message = "Parent not found" });

            // Colonnes dédiées (26/11/2026) : les réglages ne sont plus rangés en JSON dans la bio.
            if (settings.WeeklyReport.HasValue) parent.ParentWeeklyReport = settings.WeeklyReport.Value;
            if (settings.ChildrenComparison.HasValue) parent.ParentChildrenComparison = settings.ChildrenComparison.Value;

            await _db.SaveChangesAsync();
            return Ok(new { message = "Settings updated", settings = SettingsView(parent) });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating parent settings");
            return StatusCode(500, new { message = "An error occurred" });
        }
    }

    /// <summary>POST /api/parent/children  lier un enfant au parent par email.</summary>
    [HttpPost("children")]
    public async Task<IActionResult> AddChild([FromBody] AddChildRequest req)
    {
        try
        {
            var parentId = User.GetUserId();
            // 07/12/2026 : l'adresse est comparée sans espaces ni majuscules. Avant, « Junior@Gmail.com »
            // ou une espace copiée avec l'adresse ne trouvait pas le compte « junior@gmail.com ».
            var email = (req.Email ?? "").Trim().ToLower();
            if (email.Length == 0) return BadRequest(new { error = "Aucun élève trouvé avec cet email" });
            var account = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email && !u.IsDeleted);
            if (account != null && account.Role != "student")
                return BadRequest(new { error = "Ce compte n'est pas un compte élève : votre enfant doit avoir son propre compte élève.", code = "not_a_student" });
            var student = account;
            if (student == null) return NotFound(new { error = "Aucun élève trouvé avec cet email" });
            if (student.Id == parentId) return BadRequest(new { error = "Ce compte n'est pas un compte élève : votre enfant doit avoir son propre compte élève.", code = "not_a_student" });

            // Le champ InitiatedBy est obligatoire (FK vers Users)  jamais
            // renseigné auparavant, ce qui plantait sur la contrainte de clé
            // étrangère dès qu'elle a été ajoutée (InitiatedBy valait 0 par
            // défaut). Corrigé ici, et on demande maintenant le consentement
            // de l'élève avant d'accorder l'accès au parent (symétrique au
            // lien prof-élève de TeacherStudentLinksController, qui a déjà ce
            // flux) plutôt que de lier instantanément sans qu'il le sache.
            var existing = await _db.ParentStudentLinks
                .FirstOrDefaultAsync(l => l.ParentId == parentId && l.StudentId == student.Id);

            if (existing != null)
            {
                if (existing.Status == "accepted")
                    return Conflict(new { error = "Cet enfant est déjà lié à votre compte" });
                if (existing.Status == "pending")
                    return Conflict(new { error = "Demande déjà envoyée, en attente de réponse de l'élève" });
            }

            // Lot 9.7b : children.max appliqué côté serveur (liens acceptés et
            // demandes en attente), 1 enfant sans abonnement.
            var limit = await Backend.Services.Entitlements.ParentLinkLimits.CheckNewLinkAsync(
                _db, HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IEntitlementService>(), parentId, student.Id);
            if (!limit.Allowed)
                return StatusCode(403, new { error = limit.Message, code = "children_limit", childrenMax = limit.Max });

            if (existing != null)
            {
                // Rejected : on relance une nouvelle demande.
                existing.Status = "pending";
                existing.InitiatedBy = parentId;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                _db.ParentStudentLinks.Add(new ParentStudentLink
                {
                    ParentId = parentId,
                    StudentId = student.Id,
                    Status = "pending",
                    InitiatedBy = parentId,
                });
            }

            await _db.SaveChangesAsync();

            // 07/12/2026 : l'élève est prévenu (notification et cloche). Avant, rien ne lui disait
            // qu'une demande l'attendait dans « Mon réseau » : la liaison restait en attente.
            try
            {
                var ntfy = HttpContext.RequestServices.GetService(typeof(Backend.Services.INtfyService)) as Backend.Services.INtfyService;
                var parent = await _db.Users.AsNoTracking().Where(u => u.Id == parentId)
                    .Select(u => new { u.FirstName, u.LastName }).FirstOrDefaultAsync();
                var parentName = $"{parent?.FirstName} {parent?.LastName}".Trim();
                if (ntfy != null)
                    await ntfy.PublishLocalizedAsync(_db, $"winplus-user-{student.Id}",
                        new("Demande de liaison parent", "Parent link request"),
                        new($"{(parentName.Length > 0 ? parentName : "Un parent")} souhaite suivre ta progression. Accepte ou refuse la demande depuis ton espace.",
                            $"{(parentName.Length > 0 ? parentName : "A parent")} would like to follow your progress. Accept or decline the request from your space."),
                        priority: "high", userId: student.Id, type: "parent_link",
                        relatedEntityType: "ParentStudentLink", relatedEntityId: existing?.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Notification de demande de liaison parent non envoyée à l'élève {Student}", student.Id);
            }

            var name = $"{student.FirstName} {student.LastName}".Trim();
            return Ok(new { success = true, studentId = student.Id, status = "pending", studentName = name });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding child");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// GET /api/parent/children/pending  demandes de liaison envoyées par ce parent et
    /// encore en attente de réponse de l'élève (annulables via DELETE children/{id}).
    /// </summary>
    [HttpGet("children/pending")]
    public async Task<IActionResult> GetPendingChildRequests()
    {
        try
        {
            var parentId = User.GetUserId();
            var pending = await _db.ParentStudentLinks
                .AsNoTracking()
                .Where(l => l.ParentId == parentId && l.Status == "pending")
                .OrderByDescending(l => l.CreatedAt)
                .Select(l => new
                {
                    l.Id,
                    l.CreatedAt,
                    Student = new { l.Student!.Id, l.Student.FirstName, l.Student.LastName, l.Student.AvatarUrl, l.Student.Email },
                })
                .ToListAsync();
            return Ok(pending);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing pending child requests");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>DELETE /api/parent/children/{childId}  délier un enfant.</summary>
    [HttpDelete("children/{childId:entityref}")]
    public async Task<IActionResult> RemoveChild([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        try
        {
            var parentId = User.GetUserId();
            var link = await _db.ParentStudentLinks.FirstOrDefaultAsync(l => l.ParentId == parentId && l.StudentId == childId);
            if (link == null) return NotFound(new { error = "Lien non trouvé" });
            // Règle explicite : délier un enfant ne rembourse jamais les crédits déjà
            // dépensés pour lui (ParentCreditLedger n'est pas touché ici), et le contenu
            // déjà acheté reste acquis sur son compte (Enrollment n'est pas touché non
            // plus). Ne pas ajouter de logique de remboursement ici.
            _db.ParentStudentLinks.Remove(link);
            await _db.SaveChangesAsync();
            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing child");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>GET /api/parent/children/{childId}/activity  activités récentes de l'enfant.</summary>
    [HttpGet("children/{childId:entityref}/activity")]
    public async Task<IActionResult> GetChildActivity([FromRoute(Name = "childId")] string childIdRef,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        try
        {
            var parentId = User.GetUserId();
            var linked = await _db.ParentStudentLinks.AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
            if (!linked) return Forbid();

            if (pageSize > 50) pageSize = 50;

            var downloads = await _db.DownloadHistories
                .AsNoTracking()
                .Where(d => d.UserId == childId)
                .Include(d => d.Subject)
                .OrderByDescending(d => d.CreatedAt)
                .Take(pageSize)
                .Select(d => new
                {
                    type = "download",
                    description = d.Subject != null ? d.Subject.Title : d.FileName ?? "Téléchargement",
                    occurredAt = d.CreatedAt,
                    score = (int?)null,
                })
                .ToListAsync();

            var quizzes = await _db.QuizAttempts
                .AsNoTracking()
                .Where(a => a.UserId == childId)
                .Include(a => a.Quiz)
                .OrderByDescending(a => a.CompletedAt)
                .Take(pageSize)
                .Select(a => new
                {
                    type = "quiz",
                    description = a.Quiz != null ? a.Quiz.Title : "Quiz",
                    occurredAt = a.CompletedAt,
                    score = (int?)((int)a.Score),
                })
                .ToListAsync();

            var activity = downloads.Cast<object>()
                .Concat(quizzes.Cast<object>())
                .OrderByDescending(x => (DateTime)((dynamic)x).occurredAt)
                .Take(pageSize)
                .ToList();

            return Ok(activity);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting child activity");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // Module 41 : GET /api/parent/alerts et PUT /api/parent/alerts/{id}/read
    // doublonnent ParentAlertController (GET /api/parent-alerts/{childId},
    // PATCH /api/parent-alerts/{id}/read), seul contrôleur appelé par le web
    // (parentExtraService) et par le mobile actuel (parent_service.dart). Ces
    // deux routes lisent la table Notifications filtrée sur Type="ParentAlert",
    // que plus rien n'écrit : elles renvoient une liste vide en pratique.
    // CONSERVÉES VOLONTAIREMENT : les versions mobiles antérieures au commit
    // mobile d0bc89f (2026-09-18) les appellent encore ; les supprimer ferait
    // échouer l'écran d'alertes de ces versions au lieu d'afficher une liste
    // vide. Suppression à décider une fois ces versions retirées.

    /// <summary>GET /api/parent/alerts  alertes WinAI pour tous les enfants du parent.</summary>
    [HttpGet("alerts")]
    public async Task<IActionResult> GetAlerts()
    {
        try
        {
            var parentId = User.GetUserId();
            var childIds = await _db.ParentStudentLinks
                .Where(l => l.ParentId == parentId && l.Status == "accepted")
                .Select(l => l.StudentId)
                .ToListAsync();

            var alerts = await _db.Notifications
                .AsNoTracking()
                .Where(n => n.UserId == parentId && n.Type == "ParentAlert")
                .OrderByDescending(n => n.CreatedAt)
                .Take(30)
                .Select(n => new
                {
                    id = n.Id,
                    type = n.RelatedEntityType ?? "tip",
                    message = n.Message,
                    createdAt = n.CreatedAt,
                    isRead = n.IsRead,
                    childId = n.RelatedEntityId,
                    childName = (string?)null,
                })
                .ToListAsync();

            return Ok(alerts);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting parent alerts");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>PUT /api/parent/alerts/{id}/read  marquer une alerte comme lue.</summary>
    [HttpPut("alerts/{id:int}/read")]
    public async Task<IActionResult> MarkAlertRead([FromRoute] int id)
    {
        try
        {
            var parentId = User.GetUserId();
            var notif = await _db.Notifications.FirstOrDefaultAsync(n => n.Id == id && n.UserId == parentId);
            if (notif == null) return NotFound(new { error = "Alerte introuvable" });
            notif.IsRead = true;
            notif.ReadAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return Ok(new { success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error marking alert read");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// GET /api/parent/ai-alerts/{childId}
    /// Proxy vers Python /api/parent-alerts/{childId}  détection d'anomalies + messages WinAI
    /// </summary>
    [HttpGet("ai-alerts/{childId:entityref}")]
    [ProducesResponseType(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(500)]
    public async Task<IActionResult> GetAIAlerts([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        try
        {
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/parent-alerts/{childId}");
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth))
                req.Headers.TryAddWithoutValidation("Authorization", auth);

            var res = await httpClient.SendAsync(req);
            var content = await res.Content.ReadAsStringAsync();

            if (!res.IsSuccessStatusCode)
            {
                _logger.LogError("Python parent-alerts returned {Status}: {Body}", res.StatusCode, content);
                return StatusCode((int)res.StatusCode, new { message = "AI alert service unavailable" });
            }

            return Content(content, "application/json");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching AI alerts for child {ChildId}", childId);
            return StatusCode(502, new { message = "Could not reach AI service" });
        }
    }
}
