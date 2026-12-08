using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using System.Linq;

using Backend.Utils;

namespace Backend.Controllers;

public record PublishParentReportRequest(int ChildId, string Content);

/// <summary>
/// Historique consultable des rapports destinés à un parent (table ParentReport) :
/// hebdomadaire automatique, à la demande d'un enseignant, capsule hebdomadaire, album annuel.
///
/// Remplace l'ancien ReportsController  l'action de création vivait déjà sur
/// POST /api/reports/parent-report (contrat déjà utilisé par le frontend, conservé ici via
/// une route absolue) et ne faisait que journaliser en attendant cette table.
///
/// Distinct de DirectMessage/Notification : ne jamais y faire migrer ces rapports.
/// </summary>
[ApiController]
[Route("api/parent-reports")]
[Authorize]
public class ParentReportController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<ParentReportController> _logger;

    public ParentReportController(ApplicationDbContext db, ILogger<ParentReportController> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Liste des rapports d'un enfant, pour le parent connecté.
    /// Route en "/child/{childId}" plutôt que "/{childId}" pour ne pas entrer en collision
    /// avec GET /api/parent-reports/{id} (détail)  les deux routes partageraient sinon le
    /// même schéma d'URL pour un paramètre de sens différent.
    /// </summary>
    [HttpGet("child/{childId:entityref}")]
    public async Task<IActionResult> GetReportsForChild([FromRoute(Name = "childId")] string childIdRef, [FromQuery] string? reportType)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        var parentId = User.GetUserId();

        var linked = await _db.ParentStudentLinks
            .AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
        if (!linked)
            return StatusCode(403, new { error = "Accès refusé : cet enfant n'est pas lié à votre compte." });

        var query = _db.ParentReports.AsNoTracking()
            .Where(r => r.ParentId == parentId && r.ChildId == childId);

        if (!string.IsNullOrWhiteSpace(reportType))
            query = query.Where(r => r.ReportType == reportType);

        var reports = await query
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new
            {
                id = r.Id,
                childId = r.ChildId,
                reportType = r.ReportType,
                capsuleText = r.CapsuleText,
                emitterType = r.EmitterType,
                isRead = r.IsRead,
                createdAt = r.CreatedAt,
            })
            .ToListAsync();

        return Ok(reports);
    }

    /// <summary>
    /// Capsule hebdomadaire la plus récente d'un enfant (dashboard uniquement,
    /// jamais l'onglet Rapports  voir ReportsTabPanel.tsx côté frontend, qui
    /// filtre déjà ReportType="CapsuleHebdo"). Pré-générée chaque lundi par
    /// WeeklyParentReportService, jamais recalculée à la demande ici.
    /// Route avant "{id:int}" : "capsule" n'est de toute façon pas un entier,
    /// mais placée ici pour rester lisible avec les autres routes nommées.
    /// </summary>
    [HttpGet("capsule/{childId:entityref}")]
    public async Task<IActionResult> GetLatestCapsule([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        var parentId = User.GetUserId();

        var linked = await _db.ParentStudentLinks
            .AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
        if (!linked)
            return StatusCode(403, new { error = "Accès refusé : cet enfant n'est pas lié à votre compte." });

        var capsule = await _db.ParentReports.AsNoTracking()
            .Where(r => r.ParentId == parentId && r.ChildId == childId && r.ReportType == "CapsuleHebdo")
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new { id = r.Id, capsuleText = r.CapsuleText, createdAt = r.CreatedAt })
            .FirstOrDefaultAsync();

        // Pas encore de capsule (premier lundi pas encore passé) : 204 sans contenu. Avant, un 404
        // volontaire, que le navigateur affichait en rouge dans la console à chaque ouverture de
        // l'espace parent alors que tout allait bien (07/12/2026).
        if (capsule == null) return NoContent();

        return Ok(capsule);
    }

    /// <summary>
    /// Dernier portefeuille de compétences calculé pour un enfant (Régularité /
    /// Autonomie / Curiosité), généré mensuellement par MonthlyPortfolioService.
    /// Route "{childId:int}/portefeuille" : "portefeuille" n'est pas un entier,
    /// aucune collision possible avec GET "{id:int}" (détail par id de rapport).
    /// </summary>
    [HttpGet("{childId:entityref}/portefeuille")]
    public async Task<IActionResult> GetPortfolio([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        var parentId = User.GetUserId();

        var linked = await _db.ParentStudentLinks
            .AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
        if (!linked)
            return StatusCode(403, new { error = "Accès refusé : cet enfant n'est pas lié à votre compte." });

        var report = await _db.ParentReports.AsNoTracking()
            .Where(r => r.ParentId == parentId && r.ChildId == childId && r.ReportType == "Portefeuille")
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync();

        // Pas encore de portrait (le calcul mensuel ne passe que le 1er du mois) :
        // un enfant lié en cours de mois restait sans portrait jusqu'à un mois.
        // On calcule le premier tout de suite, enregistré comme un portrait
        // mensuel ; les suivants restent ceux du passage mensuel.
        if (report?.Content == null)
        {
            var childName = await _db.Users.AsNoTracking()
                .Where(u => u.Id == childId)
                .Select(u => u.FirstName)
                .FirstOrDefaultAsync() ?? "Votre enfant";
            var portrait = await Backend.Services.MonthlyPortfolioService.BuildPortraitAsync(
                _db, childId, childName, DateTime.UtcNow.AddDays(-30), HttpContext.RequestAborted,
                period: "sur les 30 derniers jours", periodLabel: "30 derniers jours");
            report = new Backend.Models.Entities.ParentReport
            {
                ParentId = parentId,
                ChildId = childId,
                ReportType = "Portefeuille",
                Content = System.Text.Json.JsonSerializer.Serialize(portrait),
                EmitterType = "System",
            };
            _db.ParentReports.Add(report);
            await _db.SaveChangesAsync();
        }

        string? regularite = null, autonomie = null, curiosite = null, periode = null;
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(report.Content);
            var root = doc.RootElement;
            regularite = root.TryGetProperty("Regularite", out var r1) ? r1.GetString() : null;
            autonomie = root.TryGetProperty("Autonomie", out var r2) ? r2.GetString() : null;
            curiosite = root.TryGetProperty("Curiosite", out var r3) ? r3.GetString() : null;
            // Période couverte (« octobre 2026 », « 30 derniers jours ») ; absente des portraits d'avant le 27/11/2026.
            periode = root.TryGetProperty("Periode", out var r4) && r4.ValueKind == System.Text.Json.JsonValueKind.String ? r4.GetString() : null;
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, "Portefeuille du rapport {Id} illisible", report.Id);
        }

        return Ok(new
        {
            childId,
            regularite,
            autonomie,
            curiosite,
            periode,
            updatedAt = report.CreatedAt,
        });
    }

    /// <summary>
    /// Dernier album de fin d'année d'un enfant (YearlyAlbumService, généré
    /// manuellement via POST /api/admin/albums/generate). Route
    /// "{childId:int}/album" : "album" n'est pas un entier, aucune collision
    /// possible avec GET "{id:int}".
    /// </summary>
    [HttpGet("{childId:entityref}/album")]
    public async Task<IActionResult> GetAlbum([FromRoute(Name = "childId")] string childIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle de lien qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(childIdRef) is not { } childId) return NotFound();
        var parentId = User.GetUserId();

        var linked = await _db.ParentStudentLinks
            .AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
        if (!linked)
            return StatusCode(403, new { error = "Accès refusé : cet enfant n'est pas lié à votre compte." });

        // Module 33 (lot 7) : un aperçu généré automatiquement (IsPreviewPending)
        // reste invisible ici jusqu'à la confirmation de diffusion par un
        // administrateur  sans quoi la diffusion "manuelle et confirmée"
        // deviendrait automatique de fait.
        var report = await _db.ParentReports.AsNoTracking()
            .Where(r => r.ParentId == parentId && r.ChildId == childId && r.ReportType == "AlbumAnnuel" && !r.IsPreviewPending)
            .OrderByDescending(r => r.CreatedAt)
            .FirstOrDefaultAsync();

        // 404 volontaire (comme la capsule / le portefeuille) plutôt qu'un objet
        // vide : distingue "pas encore d'album généré" d'une vraie erreur.
        if (report?.Content == null) return NotFound();

        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(report.Content);
            var root = doc.RootElement;

            string? Get(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
            List<string> GetList(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Array
                ? v.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToList()
                : new List<string>();

            return Ok(new
            {
                childId,
                schoolYear = Get("SchoolYear"),
                subjectsWorked = Get("SubjectsWorked"),
                progression = Get("Progression"),
                topContents = GetList("TopContents"),
                goalsSummary = Get("GoalsSummary"),
                intensityWeeks = GetList("IntensityWeeks"),
                bulletin = Get("Bulletin"),
                updatedAt = report.CreatedAt,
            });
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, "Album du rapport {Id} illisible", report.Id);
            return StatusCode(500, new { error = "Album illisible." });
        }
    }

    /// <summary>Détail d'un rapport (contenu complet).</summary>
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetReport(int id)
    {
        var parentId = User.GetUserId();

        var report = await _db.ParentReports.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        if (report == null) return NotFound();
        if (report.ParentId != parentId) return StatusCode(403, new { error = "Accès refusé." });

        if (!report.IsRead)
        {
            await _db.ParentReports.Where(r => r.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.IsRead, true));
        }

        return Ok(new
        {
            id = report.Id,
            childId = report.ChildId,
            reportType = report.ReportType,
            content = report.Content,
            capsuleText = report.CapsuleText,
            emitterType = report.EmitterType,
            emitterId = report.EmitterId,
            isRead = true,
            createdAt = report.CreatedAt,
        });
    }

    /// <summary>
    /// Publie un rapport WinAI généré par un enseignant à destination des parents liés à un
    /// élève. Route absolue conservée telle qu'utilisée par le frontend (US-MSG-10)  ne passe
    /// jamais par DirectMessage.
    /// </summary>
    [HttpPost("/api/reports/parent-report")]
    [Authorize(Roles = "teacher")]
    public async Task<IActionResult> PublishParentReport([FromBody] PublishParentReportRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Content))
            return BadRequest(new { error = "Le contenu du rapport est vide." });

        var emitterId = User.GetUserId();

        // Seul un professeur de l'élève écrit à ses parents : sa classe, une
        // liaison directe acceptée, une de ses formations ou une séance de
        // tutorat réservée avec lui. Vérifié avant de chercher les parents :
        // un inconnu n'apprend pas si l'élève a des parents liés.
        var teachesChild =
            await _db.TeacherClassStudents.AnyAsync(cs => cs.StudentId == req.ChildId
                && _db.TeacherClasses.Any(tc => tc.Id == cs.TeacherClassId && tc.TeacherId == emitterId))
            || await _db.TeacherStudentLinks.AnyAsync(l => l.TeacherId == emitterId && l.StudentId == req.ChildId && l.Status == "accepted")
            || await _db.CourseEnrollments.AnyAsync(e => e.IsActive && e.UserId == req.ChildId && e.Course.InstructorId == emitterId)
            || await _db.TutorBookings.AnyAsync(b => b.StudentUserId == req.ChildId && b.TutorProfile!.UserId == emitterId);
        if (!teachesChild)
        {
            _logger.LogWarning("Rapport parent refusé : l'émetteur {EmitterId} n'enseigne pas à l'élève {ChildId}.", emitterId, req.ChildId);
            return StatusCode(403, new { error = "Vous n'enseignez pas à cet élève." });
        }

        var parentIds = await _db.ParentStudentLinks
            .Where(l => l.StudentId == req.ChildId && l.Status == "accepted")
            .Select(l => l.ParentId)
            .ToListAsync();

        if (parentIds.Count == 0)
        {
            _logger.LogWarning(
                "Rapport parent non publié : aucun parent lié et accepté pour l'élève {ChildId} (émetteur {EmitterId}).",
                req.ChildId, emitterId);
            return NotFound(new { error = "Aucun parent lié à cet élève." });
        }

        var reports = parentIds.Select(parentId => new Models.Entities.ParentReport
        {
            ParentId = parentId,
            ChildId = req.ChildId,
            ReportType = "ALaDemande",
            Content = req.Content,
            EmitterType = "Teacher",
            EmitterId = emitterId,
        }).ToList();

        _db.ParentReports.AddRange(reports);
        await _db.SaveChangesAsync();

        return Ok(new { published = true, parentCount = reports.Count });
    }
}
