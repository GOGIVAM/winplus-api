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
/// Prépa, lot 3 étape 11 : progression vers l'objectif, résultats réels et taux de réussite publiable.
///
/// GET /api/institution/prepa-results                       sessions avec examen, candidats, progression aux concours
///                                                          blancs publiés, résultats réels saisis, taux calculés
/// PUT /api/institution/prepa-results/{groupId}/results     saisir les résultats réels d'une session (vide = effacé)
/// PUT /api/institution/prepa-results/settings              publier ou non le taux de réussite
/// GET /api/institution/prepa-results/progress              progression du candidat (?childId= pour un parent)
///
/// La progression suit la moyenne sur 20 du candidat aux concours blancs publiés de sa session (étape 10),
/// comparée à l'objectif : la barre d'admissibilité du dernier concours blanc, sinon son seuil.
/// Le taux (<see cref="PrepaSuccessRate"/>) est public seulement si l'établissement le choisit et à partir de
/// 5 présents : voir <see cref="PrepaPublicResultsController"/>.
/// </summary>
[ApiController]
[Route("api/institution/prepa-results")]
[Authorize]
public class PrepaResultsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public PrepaResultsController(ApplicationDbContext db) => _db = db;

    public record ResultEntry(int StudentId, string? Outcome, string? Mention = null);
    public record ResultsRequest(List<ResultEntry>? Results);
    public record SettingsRequest(bool PublishSuccessRate);

    /// <summary>Un point de progression : la moyenne du candidat à un concours blanc publié.</summary>
    public sealed record ProgressPoint(int ContestId, string Title, DateTime PublishedAt, decimal? Average, int? Rank, int Ranked,
        string Status, bool Admissible, decimal? AdmissionBar, decimal? PassMark);

    private async Task<int?> MyInstitutionIdAsync(int userId) =>
        await _db.Users.Where(u => u.Id == userId).Select(u => u.InstitutionId).FirstOrDefaultAsync();

    /// <summary>Objectif d'un candidat : barre d'admissibilité du dernier concours blanc publié, sinon son seuil.</summary>
    internal static decimal? Target(IReadOnlyList<ProgressPoint> points) =>
        points.Count == 0 ? null : points[^1].AdmissionBar ?? points[^1].PassMark;

    /// <summary>Concours blancs publiés touchant ces sessions, calculés une fois chacun ; points par candidat, du plus ancien au plus récent.</summary>
    private async Task<Dictionary<int, List<ProgressPoint>>> ProgressAsync(IReadOnlyCollection<int> groupIds, int? institutionId)
    {
        var byStudent = new Dictionary<int, List<ProgressPoint>>();
        if (groupIds.Count == 0) return byStudent;
        var q = _db.PrepaMockContests.AsNoTracking().Include(c => c.Papers).Where(c => !c.IsDeleted && c.ResultsPublishedAt != null);
        if (institutionId is int iid) q = q.Where(c => c.InstitutionId == iid);
        var contests = (await q.OrderByDescending(c => c.ResultsPublishedAt).ThenByDescending(c => c.Id).Take(200).ToListAsync())
            .Where(c => c.GroupIdList().Intersect(groupIds).Any()).Take(30)
            .OrderBy(c => c.ResultsPublishedAt).ThenBy(c => c.Id).ToList();
        foreach (var c in contests)
        {
            var students = (await PrepaMockContestsController.CandidatesAsync(_db, c.GroupIdList())).Select(x => x.UserId).ToList();
            var scored = await PrepaMockContestsController.ScoreAsync(_db, c, students);
            var ranked = scored.Rows.Count(r => r.Status == "ranked");
            foreach (var r in scored.Rows)
            {
                if (!byStudent.TryGetValue(r.StudentId, out var list)) byStudent[r.StudentId] = list = new();
                list.Add(new ProgressPoint(c.Id, c.Title, c.ResultsPublishedAt!.Value, r.Average, r.Rank, ranked, r.Status, r.Admissible,
                    scored.AdmissionBar, c.PassMark));
            }
        }
        return byStudent;
    }

    private static object ProgressDto(IReadOnlyList<ProgressPoint> points)
    {
        var averages = points.Where(p => p.Average != null).Select(p => p.Average!.Value).ToList();
        decimal? last = averages.Count > 0 ? averages[^1] : null;
        decimal? trend = averages.Count > 1 ? averages[^1] - averages[^2] : null;
        var target = Target(points);
        return new
        {
            points = points.Select(p => new { p.ContestId, p.Title, p.PublishedAt, p.Average, p.Rank, p.Ranked, p.Status, p.Admissible, p.AdmissionBar }),
            last, trend, target,
            gap = last != null && target != null ? last - target : null,
        };
    }

    private static object? ResultDto(PrepaRealResult? r) =>
        r == null ? null : new { r.Outcome, r.Mention, r.Year, r.ExamLabel, r.UpdatedAt };

    [HttpGet]
    public async Task<IActionResult> Overview()
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var me = User.GetUserId();
        var institutionId = await MyInstitutionIdAsync(me);
        if (institutionId == null) return Ok(new { data = new { sessions = Array.Empty<object>(), publishSuccessRate = false, rates = Array.Empty<object>(), minPresented = PrepaSuccessRate.MinPresented }, success = true });

        var groups = await _db.StudyGroups.AsNoTracking()
            .Where(g => g.OwnerId == me && g.IsActive && g.ExamType != null)
            .OrderBy(g => g.ExamDate).ThenBy(g => g.Name)
            .Select(g => new { g.Id, g.PublicId, g.Name, g.ExamType, g.ExamDate, g.ConcoursEventId })
            .ToListAsync();
        var groupIds = groups.Select(g => g.Id).ToList();
        var concoursIds = groups.Where(g => g.ConcoursEventId != null).Select(g => g.ConcoursEventId!.Value).Distinct().ToList();
        var concours = await _db.ConcoursEvents.AsNoTracking().Where(c => concoursIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => $"{c.Name} {c.Year}");

        var members = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => groupIds.Contains(m.StudyGroupId) && m.Role != InstitutionTeachersController.TeacherRole)
            .Select(m => new { m.StudyGroupId, m.UserId, m.User!.FirstName, m.User.LastName })
            .ToListAsync();
        var results = await _db.PrepaRealResults.AsNoTracking().Where(r => r.InstitutionId == institutionId).ToListAsync();
        var progress = await ProgressAsync(groupIds, institutionId);
        var settings = await _db.PrepaResultSettings.AsNoTracking().FirstOrDefaultAsync(s => s.InstitutionId == institutionId);

        var sessions = groups.Select(g => new
        {
            g.Id, g.PublicId, g.Name,
            exam = InstitutionMobileController.ExamenDe(g.ExamType, g.ExamDate, g.ConcoursEventId, concours),
            year = (g.ExamDate ?? DateTime.UtcNow).Year,
            candidates = members.Where(m => m.StudyGroupId == g.Id)
                .OrderBy(m => m.LastName).ThenBy(m => m.FirstName)
                .Select(m => new
                {
                    studentId = m.UserId,
                    name = $"{m.FirstName} {m.LastName}".Trim(),
                    progress = ProgressDto(progress.GetValueOrDefault(m.UserId) ?? new()),
                    result = ResultDto(results.FirstOrDefault(r => r.GroupId == g.Id && r.StudentId == m.UserId)),
                }),
        });

        return Ok(new
        {
            data = new
            {
                sessions,
                publishSuccessRate = settings?.PublishSuccessRate ?? false,
                minPresented = PrepaSuccessRate.MinPresented,
                rates = PrepaSuccessRate.Compute(results),
            },
            success = true,
        });
    }

    [HttpPut("{groupId:entityref}/results")]
    public async Task<IActionResult> SetResults([FromRoute(Name = "groupId")] string groupRef, [FromBody] ResultsRequest req)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var me = User.GetUserId();
        var institutionId = await MyInstitutionIdAsync(me);
        if (institutionId == null) return BadRequest(new { error = "Compte non rattaché à un établissement." });
        if (await HttpContext.ResolveRefAsync(groupRef, db => db.StudyGroups) is not { } groupId) return NotFound(new { error = "Session introuvable." });
        var group = await _db.StudyGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == groupId && g.OwnerId == me && g.IsActive);
        if (group == null) return NotFound(new { error = "Session introuvable." });
        if (group.ExamType == null) return BadRequest(new { error = "Choisissez d'abord l'examen visé par la session." });

        var entries = req.Results ?? new();
        var candidates = (await PrepaMockContestsController.CandidatesAsync(_db, new List<int> { groupId })).Select(c => c.UserId).ToHashSet();
        if (entries.Any(e => !candidates.Contains(e.StudentId))) return NotFound(new { error = "Candidat introuvable." });
        foreach (var e in entries)
        {
            var o = e.Outcome?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(o) && !PrepaRealResult.Outcomes.Contains(o)) return BadRequest(new { error = "Résultat inconnu." });
            if ((e.Mention?.Trim().Length ?? 0) > 60) return BadRequest(new { error = "Mention trop longue (60 caractères au plus)." });
        }

        string label = PrepaExams.Libelle(group.ExamType);
        if (group.ConcoursEventId is int cid)
        {
            var c = await _db.ConcoursEvents.AsNoTracking().Where(x => x.Id == cid).Select(x => new { x.Name, x.Year }).FirstOrDefaultAsync();
            if (c != null) label = $"{c.Name} {c.Year}";
        }
        if (label.Length > 200) label = label[..200];
        var year = (group.ExamDate ?? DateTime.UtcNow).Year;

        var ids = entries.Select(e => e.StudentId).Distinct().ToList();
        var existing = await _db.PrepaRealResults.Where(r => r.GroupId == groupId && ids.Contains(r.StudentId)).ToListAsync();
        foreach (var e in entries.GroupBy(e => e.StudentId).Select(g => g.Last()))
        {
            var row = existing.FirstOrDefault(r => r.StudentId == e.StudentId);
            var outcome = e.Outcome?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(outcome))
            {
                if (row != null) _db.PrepaRealResults.Remove(row);
                continue;
            }
            if (row == null)
            {
                row = new PrepaRealResult { InstitutionId = institutionId.Value, GroupId = groupId, StudentId = e.StudentId };
                _db.PrepaRealResults.Add(row);
            }
            row.ExamType = group.ExamType;
            row.ConcoursEventId = group.ConcoursEventId;
            row.ExamLabel = label;
            row.Year = year;
            row.Outcome = outcome;
            row.Mention = string.IsNullOrWhiteSpace(e.Mention) ? null : e.Mention.Trim();
            row.EnteredByUserId = me;
            row.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        return Ok(new { success = true, saved = ids.Count });
    }

    [HttpPut("settings")]
    public async Task<IActionResult> SetSettings([FromBody] SettingsRequest req)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var institutionId = await MyInstitutionIdAsync(User.GetUserId());
        if (institutionId == null) return BadRequest(new { error = "Compte non rattaché à un établissement." });
        var row = await _db.PrepaResultSettings.FirstOrDefaultAsync(s => s.InstitutionId == institutionId);
        if (row == null)
        {
            row = new PrepaResultSettings { InstitutionId = institutionId.Value };
            _db.PrepaResultSettings.Add(row);
        }
        row.PublishSuccessRate = req.PublishSuccessRate;
        row.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { success = true, publishSuccessRate = row.PublishSuccessRate });
    }

    /// <summary>
    /// Progression du candidat (ou de l'enfant d'un parent) dans chacune de ses sessions de prépa qui vise un
    /// examen : compte à rebours, moyennes aux concours blancs publiés, objectif, écart, résultat réel saisi.
    /// </summary>
    [HttpGet("progress")]
    public async Task<IActionResult> Progress([FromQuery] string? childId = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });
        var groups = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.UserId == me && m.Role != InstitutionTeachersController.TeacherRole
                && m.StudyGroup != null && m.StudyGroup.IsActive && m.StudyGroup.ExamType != null)
            .Select(m => new { m.StudyGroup!.Id, m.StudyGroup.Name, m.StudyGroup.ExamType, m.StudyGroup.ExamDate, m.StudyGroup.ConcoursEventId })
            .ToListAsync();
        if (groups.Count == 0) return Ok(new { data = Array.Empty<object>(), success = true });

        var groupIds = groups.Select(g => g.Id).ToList();
        var concoursIds = groups.Where(g => g.ConcoursEventId != null).Select(g => g.ConcoursEventId!.Value).Distinct().ToList();
        var concours = await _db.ConcoursEvents.AsNoTracking().Where(c => concoursIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => $"{c.Name} {c.Year}");
        var results = await _db.PrepaRealResults.AsNoTracking().Where(r => r.StudentId == me && groupIds.Contains(r.GroupId)).ToListAsync();

        var data = new List<object>();
        foreach (var g in groups.OrderBy(g => g.ExamDate))
        {
            var mine = (await ProgressAsync(new[] { g.Id }, null)).GetValueOrDefault(me) ?? new();
            data.Add(new
            {
                groupId = g.Id, groupName = g.Name,
                exam = InstitutionMobileController.ExamenDe(g.ExamType, g.ExamDate, g.ConcoursEventId, concours),
                progress = ProgressDto(mine),
                result = ResultDto(results.FirstOrDefault(r => r.GroupId == g.Id)),
            });
        }
        return Ok(new { data, success = true });
    }
}

/// <summary>
/// Taux de réussite publiés par les prépas (lot 3 étape 11), en accès anonyme : seulement les établissements
/// vérifiés qui ont choisi de publier, et seulement les examens d'une année à partir de 5 présents. Chaque ligne
/// donne le nombre d'admis, de présents et l'année.
///
/// GET /api/prepa-results/public?concours={slug}        prépas d'un concours (page publique /concours/{slug})
/// GET /api/prepa-results/public?institution={id}       taux publiés d'un établissement
/// </summary>
[ApiController]
[Route("api/prepa-results/public")]
[AllowAnonymous]
public class PrepaPublicResultsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public PrepaPublicResultsController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string? concours = null, [FromQuery] string? institution = null)
    {
        var published = _db.PrepaResultSettings.AsNoTracking().Where(s => s.PublishSuccessRate).Select(s => s.InstitutionId);
        var institutions = _db.Institutions.AsNoTracking().Where(i => !i.IsDeleted && i.IsActive && i.VerifiedAt != null && published.Contains(i.Id));

        IQueryable<PrepaRealResult> q = _db.PrepaRealResults.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(institution))
        {
            if (await HttpContext.ResolveRefAsync(institution, db => db.Institutions) is not { } iid) return NotFound();
            q = q.Where(r => r.InstitutionId == iid);
        }
        else if (!string.IsNullOrWhiteSpace(concours))
        {
            var slug = concours.Trim().ToLowerInvariant();
            var codes = PrepaSuccessRate.CodesForSlug(slug).ToList();
            var events = await _db.ConcoursEvents.AsNoTracking().Where(e => e.Slug == slug).Select(e => e.Id).ToListAsync();
            q = q.Where(r => (r.ExamType != null && codes.Contains(r.ExamType)) || (r.ConcoursEventId != null && events.Contains(r.ConcoursEventId.Value)));
        }
        else return BadRequest(new { error = "Précisez un concours ou un établissement." });

        var visible = await institutions.Select(i => new { i.Id, i.PublicId, i.Name, i.City }).ToListAsync();
        var ids = visible.Select(i => i.Id).ToList();
        var rows = await q.Where(r => ids.Contains(r.InstitutionId)).Take(20000).ToListAsync();

        var data = rows.GroupBy(r => r.InstitutionId)
            .SelectMany(g =>
            {
                var who = visible.First(i => i.Id == g.Key);
                return PrepaSuccessRate.Compute(g).Where(l => l.Publishable)
                    // Une ligne par examen : l'année la plus récente.
                    .GroupBy(l => (l.ExamType, l.ConcoursEventId)).Select(x => x.First())
                    .Select(l => new
                    {
                        institutionId = who.PublicId, institutionName = who.Name, city = who.City,
                        l.ExamType, l.ExamLabel, l.Year, l.Admitted, l.Presented, l.Rate,
                    });
            })
            .OrderByDescending(x => x.Year).ThenByDescending(x => x.Rate).ThenByDescending(x => x.Presented)
            .Take(50)
            .ToList();
        return Ok(new { data, minPresented = PrepaSuccessRate.MinPresented, success = true });
    }
}
