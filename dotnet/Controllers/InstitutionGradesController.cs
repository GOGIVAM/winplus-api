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
/// Notes du mode École (07/12/2026, lot 4 étape 13b) : périodes de notation (séquences/trimestres),
/// coefficients par classe, saisie et lecture des notes. Les moyennes, le rang et le bulletin PDF viennent aux
/// étapes 13c/d/e. S'appuie sur SQL_SchoolGrades et SQL_SchoolYears.
///
/// GET  /api/institution/grades/periods?groupId=&amp;year=     périodes applicables à une classe (ses propres, sinon établissement)
/// POST /api/institution/grades/periods/provision           créer 6 séquences + 3 trimestres pour une année (établissement ou classe)
/// GET  /api/institution/grades/coefficients?groupId=&amp;series=  coefficients effectifs d'une classe (suggérés si aucun)
/// PUT  /api/institution/grades/coefficients?groupId=        définir/ajuster les coefficients d'une classe
/// GET  /api/institution/grades?groupId=&amp;periodId=           grille de saisie : élèves × matières, notes existantes
/// PUT  /api/institution/grades?groupId=&amp;periodId=           saisir/modifier les notes d'une période
/// GET  /api/institution/grades/mine?childId=&amp;year=          notes de l'élève (ou de l'enfant du parent)
///
/// Droits (étape 15b, <see cref="SchoolClassAccess"/>) : l'établissement fait tout ; le professeur d'une matière lit et
/// saisit les notes de ses matières ; le professeur principal lit toutes les notes de la classe. Années, périodes et
/// coefficients restent au compte de l'établissement.
/// </summary>
[ApiController]
[Route("api/institution/grades")]
[Authorize]
public class InstitutionGradesController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public InstitutionGradesController(ApplicationDbContext db) => _db = db;

    public record ProvisionRequest(string? Year, int? GroupId);
    public record CoefficientItem(string Subject, decimal Coefficient);
    public record CoefficientsRequest(List<CoefficientItem> Items);
    public record GradeItem(int StudentId, string Subject, decimal? Score);
    public record GradesRequest(List<GradeItem> Items);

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

    private Task<SchoolClassAccess.Access?> AccessAsync(int groupId) =>
        SchoolClassAccess.ForAsync(_db, User.GetUserId(), User.GetUserRole(), groupId);

    /// <summary>Élèves de la classe au rattachement accepté (consentement, audit du 30/11).</summary>
    private async Task<List<(int Id, string Name)>> RosterAsync(int groupId, int institutionId)
    {
        var members = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.StudyGroupId == groupId && m.Role != InstitutionTeachersController.TeacherRole)
            .Select(m => m.UserId).ToListAsync();
        var accepted = await _db.InstitutionStudents.AsNoTracking()
            .Where(s => s.InstitutionId == institutionId && members.Contains(s.StudentId) && s.IsActive
                     && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
            .Select(s => s.StudentId).ToListAsync();
        var users = await _db.Users.AsNoTracking().Where(u => accepted.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToListAsync();
        return users
            .Select(u => (u.Id, Name: string.IsNullOrWhiteSpace($"{u.FirstName} {u.LastName}".Trim()) ? u.Email : $"{u.FirstName} {u.LastName}".Trim()))
            .OrderBy(u => u.Name).ToList();
    }

    /// <summary>Libellé de l'année active de l'établissement (ou null).</summary>
    private async Task<string?> ActiveYearAsync(int iid) =>
        await _db.SchoolYears.AsNoTracking()
            .Where(y => y.InstitutionId == iid && y.Status == SchoolYearStatuses.Active && !y.IsDeleted)
            .Select(y => y.Label).FirstOrDefaultAsync();

    /// <summary>Périodes d'une classe pour une année : ses périodes propres si elles existent, sinon celles de l'établissement.</summary>
    private async Task<List<GradingPeriod>> PeriodsAsync(int iid, int groupId, string year)
    {
        var own = await _db.GradingPeriods.AsNoTracking()
            .Where(p => p.InstitutionId == iid && p.StudyGroupId == groupId && p.SchoolYear == year && !p.IsDeleted)
            .OrderBy(p => p.Kind).ThenBy(p => p.Ordinal).ToListAsync();
        if (own.Count > 0) return own;
        return await _db.GradingPeriods.AsNoTracking()
            .Where(p => p.InstitutionId == iid && p.StudyGroupId == null && p.SchoolYear == year && !p.IsDeleted)
            .OrderBy(p => p.Kind).ThenBy(p => p.Ordinal).ToListAsync();
    }

    private static object PeriodDto(GradingPeriod p) => new
    {
        p.Id, p.PublicId, p.Kind, p.Name, p.Ordinal, p.ParentPeriodId, p.SchoolYear,
        scope = p.StudyGroupId == null ? "institution" : "class",
        p.StartsOn, p.EndsOn,
    };

    [HttpGet("periods")]
    public async Task<IActionResult> Periods([FromQuery] int groupId, [FromQuery] string? year = null)
    {
        if (await AccessAsync(groupId) is not { } access) return NotFound(new { error = "Classe introuvable." });
        var iid = access.InstitutionId;
        var y = string.IsNullOrWhiteSpace(year) ? await ActiveYearAsync(iid) : year.Trim();
        if (string.IsNullOrWhiteSpace(y)) return Ok(new { data = new { year = (string?)null, periods = Array.Empty<object>() }, success = true });
        var periods = await PeriodsAsync(iid, groupId, y);
        return Ok(new { data = new { year = y, periods = periods.Select(PeriodDto) }, success = true });
    }

    /// <summary>Crée les 6 séquences regroupées en 3 trimestres (standard officiel) pour une année, au niveau établissement ou d'une classe.</summary>
    [HttpPost("periods/provision")]
    public async Task<IActionResult> ProvisionPeriods([FromBody] ProvisionRequest req)
    {
        // Le périmètre (établissement ou classe) se décide via GroupId : il faut pouvoir gérer la classe citée,
        // et dans tous les cas on résout l'établissement à partir d'un compte établissement.
        int iid;
        int? scopeGroupId = req.GroupId;
        if (req.GroupId is int gid)
        {
            if (await ManagedInstitutionAsync(gid) is not int found) return NotFound(new { error = "Classe introuvable." });
            iid = found;
        }
        else
        {
            if (User.GetUserRole() != "institution") return Forbid();
            var me = User.GetUserId();
            if (await _db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.InstitutionId).FirstOrDefaultAsync() is not int myIid)
                return Forbid();
            iid = myIid;
        }

        var year = string.IsNullOrWhiteSpace(req.Year) ? await ActiveYearAsync(iid) : req.Year.Trim();
        if (string.IsNullOrWhiteSpace(year)) return BadRequest(new { error = "Aucune année scolaire active : créez-en une d'abord." });
        if (year.Length > 9) return BadRequest(new { error = "Libellé d'année trop long (max 9 caractères, ex. 2026-2027)." });

        var exists = await _db.GradingPeriods.AnyAsync(p => p.InstitutionId == iid && p.StudyGroupId == scopeGroupId
            && p.SchoolYear == year && !p.IsDeleted);
        if (exists) return Conflict(new { error = "Les périodes de cette année existent déjà pour ce périmètre." });

        var me2 = User.GetUserId();
        var now = DateTime.UtcNow;
        var terms = new List<GradingPeriod>();
        for (var t = 1; t <= 3; t++)
            terms.Add(new GradingPeriod { InstitutionId = iid, StudyGroupId = scopeGroupId, SchoolYear = year,
                Kind = GradingPeriodKinds.Term, Name = $"Trimestre {t}", Ordinal = t, CreatedByUserId = me2, CreatedAt = now });
        _db.GradingPeriods.AddRange(terms);
        await _db.SaveChangesAsync(); // pour obtenir les Id des trimestres

        var sequences = new List<GradingPeriod>();
        for (var s = 1; s <= 6; s++)
        {
            var parent = terms[(s - 1) / 2]; // séq 1-2 → T1, 3-4 → T2, 5-6 → T3
            sequences.Add(new GradingPeriod { InstitutionId = iid, StudyGroupId = scopeGroupId, SchoolYear = year,
                Kind = GradingPeriodKinds.Sequence, Name = $"Séquence {s}", Ordinal = s, ParentPeriodId = parent.Id,
                CreatedByUserId = me2, CreatedAt = now });
        }
        _db.GradingPeriods.AddRange(sequences);
        await _db.SaveChangesAsync();

        return Ok(new { data = new { year, scope = scopeGroupId == null ? "institution" : "class", terms = terms.Count, sequences = sequences.Count }, success = true });
    }

    [HttpGet("coefficients")]
    public async Task<IActionResult> Coefficients([FromQuery] int groupId, [FromQuery] string? series = null)
    {
        if (await AccessAsync(groupId) is null) return NotFound(new { error = "Classe introuvable." });
        var rows = await _db.SubjectCoefficients.AsNoTracking()
            .Where(c => c.StudyGroupId == groupId).OrderBy(c => c.Subject).ToListAsync();
        if (rows.Count > 0)
            return Ok(new { data = new { suggested = false, items = rows.Select(c => new { c.Subject, c.Coefficient, c.Source }) }, success = true });
        // Aucun coefficient : on propose le modèle par défaut de la série (non enregistré tant que l'établissement ne valide pas).
        var defaults = SchoolCoefficients.DefaultFor(series);
        return Ok(new { data = new { suggested = true, series = series, items = defaults.Select(d => new { d.Subject, d.Coefficient, source = SubjectCoefficients_SourceOfficial }) }, success = true });
    }

    private const string SubjectCoefficients_SourceOfficial = CoefficientSources.Official;

    [HttpPut("coefficients")]
    public async Task<IActionResult> SetCoefficients([FromQuery] int groupId, [FromBody] CoefficientsRequest req)
    {
        if (await ManagedInstitutionAsync(groupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        if (req.Items == null || req.Items.Count == 0) return BadRequest(new { error = "Aucune matière." });
        var clean = req.Items
            .Select(i => new { Subject = (i.Subject ?? "").Trim(), i.Coefficient })
            .Where(i => i.Subject.Length > 0)
            .GroupBy(i => i.Subject).Select(g => g.Last()).ToList();
        if (clean.Count == 0) return BadRequest(new { error = "Aucune matière valide." });
        if (clean.Any(i => i.Subject.Length > 100)) return BadRequest(new { error = "Nom de matière trop long (max 100)." });
        if (clean.Any(i => i.Coefficient <= 0 || i.Coefficient > 20)) return BadRequest(new { error = "Coefficient entre 0 (exclu) et 20." });

        var me = User.GetUserId();
        var now = DateTime.UtcNow;
        var existing = await _db.SubjectCoefficients.Where(c => c.StudyGroupId == groupId).ToListAsync();
        var keep = clean.Select(i => i.Subject).ToHashSet();
        // Retirer les matières absentes du nouvel ensemble.
        foreach (var e in existing.Where(e => !keep.Contains(e.Subject))) _db.SubjectCoefficients.Remove(e);
        foreach (var item in clean)
        {
            var row = existing.FirstOrDefault(e => e.Subject == item.Subject);
            if (row == null)
            {
                row = new SubjectCoefficient { InstitutionId = iid, StudyGroupId = groupId, Subject = item.Subject, CreatedByUserId = me, CreatedAt = now };
                _db.SubjectCoefficients.Add(row);
            }
            else row.UpdatedAt = now;
            row.Coefficient = item.Coefficient;
            row.Source = CoefficientSources.Custom; // saisi/validé par l'établissement
        }
        await _db.SaveChangesAsync();
        return Ok(new { data = new { count = clean.Count }, success = true });
    }

    /// <summary>Charge une période de notation en vérifiant qu'elle appartient au périmètre de la classe.</summary>
    private async Task<GradingPeriod?> PeriodForGroupAsync(int iid, int groupId, int periodId)
    {
        var p = await _db.GradingPeriods.AsNoTracking().FirstOrDefaultAsync(x => x.Id == periodId && x.InstitutionId == iid && !x.IsDeleted);
        if (p == null) return null;
        if (p.StudyGroupId != null && p.StudyGroupId != groupId) return null; // période d'une autre classe
        return p;
    }

    [HttpGet]
    public async Task<IActionResult> Grid([FromQuery] int groupId, [FromQuery] int periodId)
    {
        if (await AccessAsync(groupId) is not { } access) return NotFound(new { error = "Classe introuvable." });
        var iid = access.InstitutionId;
        var period = await PeriodForGroupAsync(iid, groupId, periodId);
        if (period == null) return NotFound(new { error = "Période introuvable." });
        var roster = await RosterAsync(groupId, iid);
        // Un professeur de matière ne voit que ses matières ; le principal et l'établissement voient tout.
        var coefficients = (await _db.SubjectCoefficients.AsNoTracking()
            .Where(c => c.StudyGroupId == groupId).OrderBy(c => c.Subject)
            .Select(c => new { c.Subject, c.Coefficient }).ToListAsync())
            .Where(c => access.ReadsAll || access.Writes(c.Subject))
            .Select(c => new { c.Subject, c.Coefficient, editable = access.Writes(c.Subject) }).ToList();
        var visible = coefficients.Select(c => c.Subject).ToHashSet();
        var studentIds = roster.Select(r => r.Id).ToList();
        var grades = (await _db.SequenceGrades.AsNoTracking()
            .Where(g => g.GradingPeriodId == periodId && studentIds.Contains(g.StudentId))
            .Select(g => new { g.StudentId, g.Subject, g.Score }).ToListAsync())
            .Where(g => visible.Contains(g.Subject)).ToList();
        return Ok(new
        {
            data = new
            {
                period = PeriodDto(period),
                subjects = coefficients,
                students = roster.Select(r => new
                {
                    studentId = r.Id, name = r.Name,
                    grades = grades.Where(g => g.StudentId == r.Id).Select(g => new { g.Subject, g.Score }),
                }),
            },
            success = true,
        });
    }

    [HttpPut]
    public async Task<IActionResult> SaveGrades([FromQuery] int groupId, [FromQuery] int periodId, [FromBody] GradesRequest req)
    {
        if (await AccessAsync(groupId) is not { } access) return NotFound(new { error = "Classe introuvable." });
        var iid = access.InstitutionId;
        var period = await PeriodForGroupAsync(iid, groupId, periodId);
        if (period == null) return NotFound(new { error = "Période introuvable." });
        if (req.Items == null || req.Items.Count == 0) return BadRequest(new { error = "Aucune note." });
        if (req.Items.Any(i => i.Score is < 0 or > 20)) return BadRequest(new { error = "Note entre 0 et 20." });

        var roster = (await RosterAsync(groupId, iid)).Select(r => r.Id).ToHashSet();
        if (req.Items.Any(i => !roster.Contains(i.StudentId)))
            return BadRequest(new { error = "Un élève ne fait pas partie de la classe." });
        var subjects = (await _db.SubjectCoefficients.AsNoTracking().Where(c => c.StudyGroupId == groupId).Select(c => c.Subject).ToListAsync()).ToHashSet();
        if (subjects.Count == 0) return BadRequest(new { error = "Définissez d'abord les matières et coefficients de la classe." });
        if (req.Items.Any(i => !subjects.Contains((i.Subject ?? "").Trim())))
            return BadRequest(new { error = "Une matière saisie n'appartient pas à la classe." });
        if (req.Items.Any(i => !access.Writes((i.Subject ?? "").Trim())))
            return StatusCode(403, new { error = "Vous ne pouvez saisir que les notes de vos matières." });

        var me = User.GetUserId();
        var now = DateTime.UtcNow;
        var existing = await _db.SequenceGrades.Where(g => g.GradingPeriodId == periodId && roster.Contains(g.StudentId)).ToListAsync();
        foreach (var item in req.Items.GroupBy(i => new { i.StudentId, Subject = (i.Subject ?? "").Trim() }).Select(g => g.Last()))
        {
            var subject = item.Subject.Trim();
            var row = existing.FirstOrDefault(g => g.StudentId == item.StudentId && g.Subject == subject);
            if (row == null)
            {
                row = new SequenceGrade { GradingPeriodId = periodId, StudentId = item.StudentId, Subject = subject, CreatedAt = now };
                _db.SequenceGrades.Add(row);
                existing.Add(row);
            }
            else row.UpdatedAt = now;
            row.Score = item.Score;
            row.GradedByUserId = me;
        }
        await _db.SaveChangesAsync();
        return Ok(new { data = new { saved = req.Items.Count }, success = true });
    }

    /// <summary>Notes de l'élève (ou de l'enfant d'un parent relié, ?childId=) pour une année : périodes et notes par matière.</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] string? childId = null, [FromQuery] string? year = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });

        // Classe(s) d'établissement de l'élève et établissement de rattachement accepté.
        var groupIds = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.UserId == me && m.Role != InstitutionTeachersController.TeacherRole).Select(m => m.StudyGroupId).ToListAsync();
        var attach = await _db.InstitutionStudents.AsNoTracking()
            .Where(s => s.StudentId == me && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
            .Select(s => s.InstitutionId).FirstOrDefaultAsync();
        if (attach == 0 || groupIds.Count == 0) return Ok(new { data = new { year = (string?)null, classes = Array.Empty<object>() }, success = true });

        var y = string.IsNullOrWhiteSpace(year) ? await ActiveYearAsync(attach) : year.Trim();
        if (string.IsNullOrWhiteSpace(y)) return Ok(new { data = new { year = (string?)null, classes = Array.Empty<object>() }, success = true });

        var result = new List<object>();
        foreach (var gid in groupIds)
        {
            var periods = await PeriodsAsync(attach, gid, y);
            if (periods.Count == 0) continue;
            var periodIds = periods.Select(p => p.Id).ToList();
            var myGrades = await _db.SequenceGrades.AsNoTracking()
                .Where(g => periodIds.Contains(g.GradingPeriodId) && g.StudentId == me)
                .Select(g => new { g.GradingPeriodId, g.Subject, g.Score }).ToListAsync();
            var groupName = await _db.StudyGroups.AsNoTracking().Where(x => x.Id == gid).Select(x => x.Name).FirstOrDefaultAsync();
            result.Add(new
            {
                groupId = gid, groupName,
                periods = periods.Where(p => p.Kind == GradingPeriodKinds.Sequence).Select(p => new
                {
                    p.Id, p.Name, p.Ordinal, p.ParentPeriodId,
                    grades = myGrades.Where(g => g.GradingPeriodId == p.Id).Select(g => new { g.Subject, g.Score }),
                }),
            });
        }
        return Ok(new { data = new { year = y, classes = result }, success = true });
    }
}
