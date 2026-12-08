using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// Moyennes, rang et bulletin officiel du mode École (08/12/2026, lot 4 étapes 13c/d/e), calculés à la lecture
/// depuis les notes de l'étape 13b (voir <see cref="SchoolReportCalculator"/>). S'appuie sur SQL_SchoolReportPublications.
///
/// GET    /api/institution/report-cards/results?groupId=&amp;periodId=&amp;year=   résultats de la classe (sans periodId : bilan annuel)
/// GET    /api/institution/report-cards/pdf?groupId=&amp;periodId=&amp;studentId=&amp;lang=  bulletins PDF (un élève, ou toute la classe)
/// POST   /api/institution/report-cards/publish                        publier : { groupId, periodId?, year? } (élèves et parents prévenus)
/// DELETE /api/institution/report-cards/publish?groupId=&amp;periodId=&amp;year=  retirer la publication
/// GET    /api/institution/report-cards/mine?childId=&amp;year=          résultats publiés de l'élève (ou de l'enfant du parent)
/// GET    /api/institution/report-cards/mine/pdf?childId=&amp;groupId=&amp;periodId=&amp;year=&amp;lang=  son bulletin PDF publié
///
/// Résultats et PDF de la classe : établissement et professeur principal (étape 15b) ; publication : établissement seul.
/// L'élève et ses parents ne voient la moyenne générale, le rang et le bulletin qu'après publication.
/// </summary>
[ApiController]
[Route("api/institution/report-cards")]
[Authorize]
public class InstitutionReportCardsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IServiceScopeFactory? _scopes;
    private readonly ILogger<InstitutionReportCardsController>? _logger;

    public InstitutionReportCardsController(ApplicationDbContext db, IServiceScopeFactory? scopes = null,
        ILogger<InstitutionReportCardsController>? logger = null)
    {
        _db = db;
        _scopes = scopes;
        _logger = logger;
    }

    public record PublishRequest(int GroupId, int? PeriodId, string? Year);

    /// <summary>Établissement propriétaire de la classe si le compte connecté est l'établissement (profs = étape 15b).</summary>
    private async Task<int?> ManagedInstitutionAsync(int groupId)
    {
        if (User.GetUserRole() != "institution") return null;
        var me = User.GetUserId();
        var ownerInstitution = await _db.StudyGroups.AsNoTracking()
            .Where(g => g.Id == groupId && g.IsActive)
            .Select(g => g.Owner != null ? g.Owner.InstitutionId : null).FirstOrDefaultAsync();
        if (ownerInstitution is not int iid) return null;
        var mine = await _db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.InstitutionId).FirstOrDefaultAsync();
        return mine == iid ? iid : null;
    }

    /// <summary>Établissement de la classe si le compte lit tous ses résultats (établissement ou professeur principal).</summary>
    private async Task<int?> ReaderInstitutionAsync(int groupId) =>
        await SchoolClassAccess.ForAsync(_db, User.GetUserId(), User.GetUserRole(), groupId) is { ReadsAll: true } a ? a.InstitutionId : null;

    private async Task<string?> YearAsync(int iid, string? year) =>
        string.IsNullOrWhiteSpace(year) ? await SchoolReportCards.ActiveYearAsync(_db, iid) : year.Trim();

    [HttpGet("results")]
    public async Task<IActionResult> Results([FromQuery] int groupId, [FromQuery] int? periodId = null, [FromQuery] string? year = null)
    {
        if (await ReaderInstitutionAsync(groupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        if (await YearAsync(iid, year) is not { Length: > 0 } y) return BadRequest(new { error = "Aucune année scolaire active : créez-en une d'abord." });
        var report = await SchoolReportCards.BuildAsync(_db, iid, groupId, y, periodId);
        if (report == null) return NotFound(new { error = "Période introuvable." });
        return Ok(new
        {
            data = new
            {
                @class = SchoolReportCards.ClassDto(report),
                students = report.Results.Students
                    .OrderBy(s => s.Rank ?? int.MaxValue).ThenBy(s => report.Students.First(x => x.Id == s.StudentId).Name)
                    .Select(s => SchoolReportCards.StudentDto(report, s)),
            },
            success = true,
        });
    }

    [HttpGet("pdf")]
    public async Task<IActionResult> Pdf([FromQuery] int groupId, [FromQuery] int? periodId = null, [FromQuery] int? studentId = null,
        [FromQuery] string? year = null, [FromQuery] string? lang = null)
    {
        if (await ReaderInstitutionAsync(groupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        if (await YearAsync(iid, year) is not { Length: > 0 } y) return BadRequest(new { error = "Aucune année scolaire active : créez-en une d'abord." });
        var report = await SchoolReportCards.BuildAsync(_db, iid, groupId, y, periodId);
        if (report == null) return NotFound(new { error = "Période introuvable." });
        if (report.Students.Count == 0) return BadRequest(new { error = "Aucun élève dans cette classe." });
        if (studentId is int sid && report.Students.All(s => s.Id != sid)) return NotFound(new { error = "Élève introuvable dans cette classe." });
        var bytes = SchoolReportCardPdf.Render(report, studentId is int one ? new[] { one } : null, lang);
        return File(bytes, "application/pdf", FileName(report, studentId));
    }

    private static string FileName(SchoolReportCards.Report r, int? studentId)
    {
        static string Clean(string s) => new string(s.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray()).Trim('_');
        var who = studentId is int sid ? Clean(r.Students.First(x => x.Id == sid).Name) : Clean(r.GroupName);
        return $"bulletin_{who}_{Clean(r.PeriodName)}.pdf";
    }

    [HttpPost("publish")]
    public async Task<IActionResult> Publish([FromBody] PublishRequest req)
    {
        if (req == null || await ManagedInstitutionAsync(req.GroupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        if (await YearAsync(iid, req.Year) is not { Length: > 0 } y) return BadRequest(new { error = "Aucune année scolaire active : créez-en une d'abord." });
        var report = await SchoolReportCards.BuildAsync(_db, iid, req.GroupId, y, req.PeriodId);
        if (report == null) return NotFound(new { error = "Période introuvable." });
        if (report.PublishedAt != null) return Conflict(new { error = "Résultats déjà publiés." });
        if (report.Results.Class.Ranked == 0) return BadRequest(new { error = "Aucune note saisie pour cette période." });

        _db.SchoolReportPublications.Add(new SchoolReportPublication
        {
            InstitutionId = iid, StudyGroupId = req.GroupId, SchoolYear = y, GradingPeriodId = req.PeriodId,
            PublishedByUserId = User.GetUserId(), PublishedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
        Notify(report);
        return Ok(new { data = new { published = true, students = report.Students.Count }, success = true });
    }

    [HttpDelete("publish")]
    public async Task<IActionResult> Unpublish([FromQuery] int groupId, [FromQuery] int? periodId = null, [FromQuery] string? year = null)
    {
        if (await ManagedInstitutionAsync(groupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        if (await YearAsync(iid, year) is not { Length: > 0 } y) return BadRequest(new { error = "Aucune année scolaire active : créez-en une d'abord." });
        var rows = await _db.SchoolReportPublications
            .Where(p => p.StudyGroupId == groupId && p.SchoolYear == y && p.GradingPeriodId == periodId).ToListAsync();
        if (rows.Count == 0) return NotFound(new { error = "Résultats non publiés." });
        _db.SchoolReportPublications.RemoveRange(rows);
        await _db.SaveChangesAsync();
        return Ok(new { data = new { published = false }, success = true });
    }

    /// <summary>Prévient les élèves et leurs parents que le bulletin de la période est disponible.</summary>
    private void Notify(SchoolReportCards.Report report)
    {
        if (_scopes == null || _logger == null) return;
        var ids = report.Students.Select(s => s.Id).ToList();
        var period = report.PeriodKind == "annual" ? $"{report.Year}" : report.PeriodName;
        var group = report.GroupId;
        InstitutionParentNotices.NotifyParents(_scopes, _logger, ids, child =>
        {
            var k = InstitutionParentNotices.Child(child);
            return (new($"Bulletin de {k.Fr} · {period}", $"{k.En}'s report card · {period}"),
                new("La moyenne, le rang et le bulletin sont disponibles dans le suivi de l'enfant.",
                    "The average, rank and report card are available in your child's follow-up."));
        }, "SchoolReport", "SchoolReport", group);

        var scopes = _scopes;
        var logger = _logger;
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            var ntfy = scope.ServiceProvider.GetRequiredService<INtfyService>();
            var db = scope.ServiceProvider.GetService<ApplicationDbContext>();
            foreach (var id in ids)
            {
                try
                {
                    await ntfy.PublishLocalizedAsync(db, $"winplus-user-{id}", new($"Bulletin · {period}", $"Report card · {period}"),
                        new("Ton bulletin est disponible : ta moyenne, ton rang et le PDF sont dans Mes notes.",
                            "Your report card is available: your average, rank and PDF are in My grades."),
                        userId: id, type: "SchoolReport", relatedEntityType: "SchoolReport", relatedEntityId: group);
                }
                catch (Exception ex) { logger.LogWarning(ex, "Bulletin de la classe {GroupId} non notifié à {UserId}", group, id); }
            }
        });
    }

    /// <summary>Classes d'établissement de l'élève et établissement de rattachement accepté.</summary>
    private async Task<(int Institution, List<int> Groups)> StudentScopeAsync(int studentId)
    {
        var groupIds = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.UserId == studentId && m.Role != InstitutionTeachersController.TeacherRole).Select(m => m.StudyGroupId).ToListAsync();
        var attach = await _db.InstitutionStudents.AsNoTracking()
            .Where(s => s.StudentId == studentId && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
            .Select(s => s.InstitutionId).FirstOrDefaultAsync();
        return (attach, groupIds);
    }

    /// <summary>Résultats publiés de l'élève (ou de l'enfant d'un parent relié, ?childId=), par classe et par période publiée.</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] string? childId = null, [FromQuery] string? year = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });
        var (iid, groups) = await StudentScopeAsync(me);
        if (iid == 0 || groups.Count == 0) return Ok(new { data = new { year = (string?)null, reports = Array.Empty<object>() }, success = true });
        if (await YearAsync(iid, year) is not { Length: > 0 } y) return Ok(new { data = new { year = (string?)null, reports = Array.Empty<object>() }, success = true });

        var publications = await _db.SchoolReportPublications.AsNoTracking()
            .Where(p => p.InstitutionId == iid && groups.Contains(p.StudyGroupId) && p.SchoolYear == y)
            .OrderBy(p => p.PublishedAt).ToListAsync();
        var reports = new List<object>();
        foreach (var pub in publications)
        {
            var report = await SchoolReportCards.BuildAsync(_db, iid, pub.StudyGroupId, y, pub.GradingPeriodId);
            var mine = report?.Results.Students.FirstOrDefault(s => s.StudentId == me);
            if (report == null || mine == null) continue;
            reports.Add(new { @class = SchoolReportCards.ClassDto(report), student = SchoolReportCards.StudentDto(report, mine) });
        }
        return Ok(new { data = new { year = y, reports }, success = true });
    }

    [HttpGet("mine/pdf")]
    public async Task<IActionResult> MinePdf([FromQuery] int groupId, [FromQuery] int? periodId = null, [FromQuery] string? childId = null,
        [FromQuery] string? year = null, [FromQuery] string? lang = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });
        var (iid, groups) = await StudentScopeAsync(me);
        if (iid == 0 || !groups.Contains(groupId)) return NotFound(new { error = "Classe introuvable." });
        if (await YearAsync(iid, year) is not { Length: > 0 } y) return NotFound(new { error = "Résultats non publiés." });
        var report = await SchoolReportCards.BuildAsync(_db, iid, groupId, y, periodId);
        if (report == null || report.PublishedAt == null || report.Students.All(s => s.Id != me))
            return NotFound(new { error = "Résultats non publiés." });
        return File(SchoolReportCardPdf.Render(report, new[] { me }, lang), "application/pdf", FileName(report, me));
    }
}
