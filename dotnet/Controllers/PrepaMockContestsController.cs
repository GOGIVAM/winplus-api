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
/// Prépa, lot 3 étape 10 : concours blancs à plusieurs épreuves.
///
/// GET    /api/institution/prepa-contests                              concours blancs de l'établissement
/// POST   /api/institution/prepa-contests                              créer (sessions, épreuves, coefficients, règles)
/// GET    /api/institution/prepa-contests/{id}                         épreuves, notes, classement, admissibilité
/// PUT    /api/institution/prepa-contests/{id}/papers/{paperId}/marks  saisir les notes d'une épreuve (copies papier)
/// POST   /api/institution/prepa-contests/{id}/publish                 publier les résultats (candidats et parents prévenus)
/// DELETE /api/institution/prepa-contests/{id}                         supprimer
/// GET    /api/institution/prepa-contests/mine                         concours blancs du candidat (?childId= pour un parent)
///
/// Calcul : <see cref="PrepaContestScoring"/>. Une épreuve en ligne lit les copies de son examen blanc
/// (<see cref="InstitutionMockExamsController.CopiesAsync(ApplicationDbContext, InstitutionMockExam, List{int})"/>).
/// </summary>
[ApiController]
[Route("api/institution/prepa-contests")]
[Authorize]
public class PrepaMockContestsController : ControllerBase
{
    public const int MaxPapers = 12;

    private readonly ApplicationDbContext _db;
    private readonly ILogger<PrepaMockContestsController> _logger;
    private readonly IServiceScopeFactory _scopes;

    public PrepaMockContestsController(ApplicationDbContext db, ILogger<PrepaMockContestsController> logger, IServiceScopeFactory scopes)
    {
        _db = db;
        _logger = logger;
        _scopes = scopes;
    }

    public record PaperRequest(string Subject, decimal Coefficient, decimal? MaxMark = null, int? MockExamId = null);
    public record CreateContestRequest(string? Title, List<int>? GroupIds, List<PaperRequest>? Papers,
        int? AdmitCount = null, decimal? PassMark = null, decimal? EliminatoryMark = null);
    public record MarkEntry(int StudentId, decimal? Mark, bool Absent = false);
    public record MarksRequest(List<MarkEntry>? Marks);

    private async Task<int?> MyInstitutionIdAsync(int userId) =>
        await _db.Users.Where(u => u.Id == userId).Select(u => u.InstitutionId).FirstOrDefaultAsync();

    private Task<List<(int UserId, int GroupId, string GroupName)>> CandidatesAsync(List<int> groupIds) => CandidatesAsync(_db, groupIds);

    /// <summary>Candidats des sessions (sans les enseignants), une seule fois chacun : (candidat, session).</summary>
    internal static async Task<List<(int UserId, int GroupId, string GroupName)>> CandidatesAsync(ApplicationDbContext _db, List<int> groupIds)
    {
        var rows = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => groupIds.Contains(m.StudyGroupId) && m.Role != InstitutionTeachersController.TeacherRole)
            .Select(m => new { m.UserId, m.StudyGroupId, name = m.StudyGroup != null ? m.StudyGroup.Name : "" })
            .ToListAsync();
        return rows.GroupBy(r => r.UserId).Select(g => g.First()).Select(r => (r.UserId, r.StudyGroupId, r.name)).ToList();
    }

    private async Task<PrepaMockContest?> OwnedAsync(string idRef, bool tracking = false)
    {
        if (User.GetUserRole() != "institution") return null;
        if (await HttpContext.ResolveRefAsync(idRef, db => db.PrepaMockContests) is not { } id) return null;
        var institutionId = await MyInstitutionIdAsync(User.GetUserId());
        var q = _db.PrepaMockContests.Include(c => c.Papers).Where(c => c.Id == id && c.InstitutionId == institutionId && !c.IsDeleted);
        return await (tracking ? q : q.AsNoTracking()).FirstOrDefaultAsync();
    }

    private Task<PrepaContestScoring.Result> ScoreAsync(PrepaMockContest c, List<int> students) => ScoreAsync(_db, c, students);

    /// <summary>
    /// Calcul complet d'un concours : notes saisies et copies en ligne des épreuves. Aussi lu par la
    /// progression des candidats (<see cref="PrepaResultsController"/>, étape 11).
    /// </summary>
    internal static async Task<PrepaContestScoring.Result> ScoreAsync(ApplicationDbContext _db, PrepaMockContest c, List<int> students)
    {
        var papers = c.Papers.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToList();
        var paperIds = papers.Select(p => p.Id).ToList();
        var entered = await _db.PrepaMockContestMarks.AsNoTracking()
            .Where(m => paperIds.Contains(m.PaperId) && students.Contains(m.StudentId))
            .ToDictionaryAsync(m => (m.PaperId, m.StudentId), m => new PrepaContestScoring.Entered(m.Mark, m.Absent));

        var online = new Dictionary<(int, int), double>();
        var examIds = papers.Where(p => p.MockExamId != null).Select(p => p.MockExamId!.Value).Distinct().ToList();
        var exams = await _db.InstitutionMockExams.AsNoTracking().Where(e => examIds.Contains(e.Id) && !e.IsDeleted).ToListAsync();
        foreach (var p in papers.Where(p => p.MockExamId != null))
        {
            var exam = exams.FirstOrDefault(e => e.Id == p.MockExamId);
            if (exam == null) continue;
            foreach (var copy in (await InstitutionMockExamsController.CopiesAsync(_db, exam, students)).Values)
                online[(p.Id, copy.UserId)] = copy.Score;
        }

        return PrepaContestScoring.Compute(
            papers.Select(p => new PrepaContestScoring.Paper(p.Id, p.Subject, p.Coefficient, p.MaxMark)).ToList(),
            students, entered, online, new PrepaContestScoring.Rules(c.AdmitCount, c.PassMark, c.EliminatoryMark));
    }

    private static object PaperDto(PrepaMockContestPaper p, string? mockExamTitle) => new
    {
        p.Id, p.Subject, p.Coefficient, p.MaxMark, p.MockExamId, mockExamTitle, online = p.MockExamId != null,
    };

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var me = User.GetUserId();
        if (User.GetUserRole() != "institution") return Forbid();
        var institutionId = await MyInstitutionIdAsync(me);
        if (institutionId == null) return Ok(new { data = Array.Empty<object>(), success = true });

        var contests = await _db.PrepaMockContests.AsNoTracking().Include(c => c.Papers)
            .Where(c => c.InstitutionId == institutionId && !c.IsDeleted)
            .OrderByDescending(c => c.CreatedAt).Take(50).ToListAsync();
        var groupNames = await _db.StudyGroups.AsNoTracking().Where(g => g.OwnerId == me).ToDictionaryAsync(g => g.Id, g => g.Name);
        var data = new List<object>();
        foreach (var c in contests)
        {
            var groups = c.GroupIdList();
            var candidates = await CandidatesAsync(groups);
            data.Add(new
            {
                c.Id, c.PublicId, c.Title, c.CreatedAt, c.ResultsPublishedAt, published = c.ResultsPublishedAt != null,
                c.AdmitCount, c.PassMark, c.EliminatoryMark,
                groups = groups.Select(id => new { id, name = groupNames.GetValueOrDefault(id) ?? "Session" }),
                papers = c.Papers.Count,
                coefficients = c.Papers.Sum(p => p.Coefficient),
                candidates = candidates.Count,
            });
        }
        return Ok(new { data, success = true });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateContestRequest req)
    {
        var me = User.GetUserId();
        if (User.GetUserRole() != "institution") return Forbid();
        var institutionId = await MyInstitutionIdAsync(me);
        if (institutionId == null) return BadRequest(new { error = "Compte non rattaché à un établissement." });

        var title = (req.Title ?? "").Trim();
        if (title.Length == 0) return BadRequest(new { error = "Donnez un titre au concours blanc." });
        if (title.Length > 200) title = title[..200];
        var groupIds = (req.GroupIds ?? new()).Distinct().ToList();
        if (groupIds.Count == 0) return BadRequest(new { error = "Choisissez au moins une session." });
        var owned = await _db.StudyGroups.CountAsync(g => groupIds.Contains(g.Id) && g.OwnerId == me && g.IsActive);
        if (owned != groupIds.Count) return NotFound(new { error = "Session introuvable." });

        var papers = req.Papers ?? new();
        if (papers.Count == 0) return BadRequest(new { error = "Ajoutez au moins une épreuve." });
        if (papers.Count > MaxPapers) return BadRequest(new { error = "Douze épreuves au plus." });
        foreach (var p in papers)
        {
            if (string.IsNullOrWhiteSpace(p.Subject) || p.Subject.Trim().Length > 100) return BadRequest(new { error = "Choisissez la matière de chaque épreuve." });
            if (p.Coefficient is < 0.5m or > 20) return BadRequest(new { error = "Coefficient entre 0,5 et 20." });
            if (p.MaxMark is { } max && max is < 1 or > 200) return BadRequest(new { error = "Barème entre 1 et 200." });
        }
        var examIds = papers.Where(p => p.MockExamId != null).Select(p => p.MockExamId!.Value).Distinct().ToList();
        if (examIds.Count > 0)
        {
            var mine = await _db.InstitutionMockExams.CountAsync(e => examIds.Contains(e.Id) && e.InstitutionId == institutionId && !e.IsDeleted);
            if (mine != examIds.Count) return NotFound(new { error = "Examen blanc introuvable." });
        }
        if (req.AdmitCount is < 1 or > 100000) return BadRequest(new { error = "Nombre de places invalide." });
        if (req.PassMark is < 0 or > 20 || req.EliminatoryMark is < 0 or > 20) return BadRequest(new { error = "Les notes se donnent sur 20." });

        var contest = new PrepaMockContest
        {
            InstitutionId = institutionId.Value, CreatedByUserId = me, Title = title, GroupIds = string.Join(',', groupIds),
            AdmitCount = req.AdmitCount, PassMark = req.PassMark, EliminatoryMark = req.EliminatoryMark,
            Papers = papers.Select((p, i) => new PrepaMockContestPaper
            {
                Subject = p.Subject.Trim(), Coefficient = p.Coefficient, MaxMark = p.MaxMark ?? 20, MockExamId = p.MockExamId, SortOrder = i,
            }).ToList(),
        };
        _db.PrepaMockContests.Add(contest);
        await _db.SaveChangesAsync();
        return Ok(new { data = new { contest.Id, contest.PublicId }, success = true });
    }

    [HttpGet("{id:entityref}")]
    public async Task<IActionResult> Get([FromRoute(Name = "id")] string idRef)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var c = await OwnedAsync(idRef);
        if (c == null) return NotFound(new { error = "Concours blanc introuvable." });

        var candidates = await CandidatesAsync(c.GroupIdList());
        var ids = candidates.Select(x => x.UserId).ToList();
        var names = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim());
        var result = await ScoreAsync(c, ids);
        var papers = c.Papers.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToList();
        var examIds = papers.Where(p => p.MockExamId != null).Select(p => p.MockExamId!.Value).ToList();
        var examTitles = await _db.InstitutionMockExams.AsNoTracking().Where(e => examIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Title);

        return Ok(new
        {
            data = new
            {
                c.Id, c.PublicId, c.Title, c.CreatedAt, c.ResultsPublishedAt, published = c.ResultsPublishedAt != null,
                c.AdmitCount, c.PassMark, c.EliminatoryMark,
                papers = papers.Select(p => PaperDto(p, p.MockExamId is { } m ? examTitles.GetValueOrDefault(m) : null)),
                paperAverages = papers.Select(p =>
                {
                    var marks = result.Rows.SelectMany(r => r.Papers).Where(x => x.PaperId == p.Id && x.Mark != null).Select(x => x.Mark!.Value).ToList();
                    return new { paperId = p.Id, average = marks.Count == 0 ? (decimal?)null : PrepaContestScoring.Round(marks.Average()), noted = marks.Count };
                }),
                candidates = candidates.Count,
                ranked = result.Rows.Count(r => r.Status == "ranked"),
                admissible = result.Admissible,
                admissionBar = result.AdmissionBar,
                rows = result.Rows.Select(r =>
                {
                    var who = candidates.First(x => x.UserId == r.StudentId);
                    return new
                    {
                        studentId = r.StudentId, name = names.GetValueOrDefault(r.StudentId) ?? "Candidat", groupName = who.GroupName,
                        r.Average, r.PartialAverage, r.Rank, r.Status, r.Admissible, r.Eliminated,
                        marks = r.Papers.Select(x => new { paperId = x.PaperId, mark = x.Mark, absent = x.Absent, source = x.Source }),
                    };
                }),
            },
            success = true,
        });
    }

    [HttpPut("{id:entityref}/papers/{paperId:int}/marks")]
    public async Task<IActionResult> SetMarks([FromRoute(Name = "id")] string idRef, int paperId, [FromBody] MarksRequest req)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var c = await OwnedAsync(idRef);
        if (c == null) return NotFound(new { error = "Concours blanc introuvable." });
        var paper = c.Papers.FirstOrDefault(p => p.Id == paperId);
        if (paper == null) return NotFound(new { error = "Épreuve introuvable." });

        var entries = req.Marks ?? new();
        var candidates = (await CandidatesAsync(c.GroupIdList())).Select(x => x.UserId).ToHashSet();
        if (entries.Any(e => !candidates.Contains(e.StudentId))) return NotFound(new { error = "Candidat introuvable." });
        if (entries.Any(e => e.Mark is { } m && (m < 0 || m > paper.MaxMark)))
            return BadRequest(new { error = "Note hors du barème de l'épreuve." });

        var me = User.GetUserId();
        var studentIds = entries.Select(e => e.StudentId).Distinct().ToList();
        var existing = await _db.PrepaMockContestMarks.Where(m => m.PaperId == paperId && studentIds.Contains(m.StudentId)).ToListAsync();
        foreach (var e in entries.GroupBy(e => e.StudentId).Select(g => g.Last()))
        {
            var row = existing.FirstOrDefault(m => m.StudentId == e.StudentId);
            // Ni note ni absence : la saisie est effacée (la copie en ligne, s'il y en a une, reprend la main).
            if (e.Mark == null && !e.Absent)
            {
                if (row != null) _db.PrepaMockContestMarks.Remove(row);
                continue;
            }
            if (row == null)
            {
                row = new PrepaMockContestMark { PaperId = paperId, StudentId = e.StudentId };
                _db.PrepaMockContestMarks.Add(row);
            }
            row.Mark = e.Absent ? null : e.Mark;
            row.Absent = e.Absent;
            row.EnteredByUserId = me;
            row.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
        return Ok(new { success = true, saved = studentIds.Count });
    }

    [HttpPost("{id:entityref}/publish")]
    public async Task<IActionResult> Publish([FromRoute(Name = "id")] string idRef)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var c = await OwnedAsync(idRef, tracking: true);
        if (c == null) return NotFound(new { error = "Concours blanc introuvable." });
        if (c.ResultsPublishedAt != null) return Conflict(new { error = "Résultats déjà publiés." });
        c.ResultsPublishedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var people = (await CandidatesAsync(c.GroupIdList())).Select(p => p.UserId).ToList();
        var title = c.Title;
        InstitutionParentNotices.NotifyParents(_scopes, _logger, people, child =>
        {
            var k = InstitutionParentNotices.Child(child);
            return (new($"Résultats de {k.Fr} · {title}", $"{k.En}'s results · {title}"),
                new("Les notes, la moyenne, le rang et l'admissibilité du concours blanc sont disponibles dans l'espace parent.",
                    "The mock competitive exam marks, average, rank and eligibility are available in the parent space."));
        }, "PrepaMockContest", "PrepaMockContest", c.Id);
        NotifyCandidates(people, new($"Résultats · {title}", $"Results · {title}"),
            new("Les résultats du concours blanc sont disponibles : tes notes, ta moyenne, ton rang et ton admissibilité.",
                "The mock competitive exam results are available: your marks, average, rank and eligibility."), c.Id);
        return Ok(new { success = true });
    }

    [HttpDelete("{id:entityref}")]
    public async Task<IActionResult> Delete([FromRoute(Name = "id")] string idRef)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var c = await OwnedAsync(idRef, tracking: true);
        if (c == null) return NotFound(new { error = "Concours blanc introuvable." });
        c.IsDeleted = true;
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    /// <summary>Concours blancs du candidat : épreuves et coefficients ; notes, moyenne, rang et admissibilité une fois publiés.</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] string? childId = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });
        var myGroups = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.UserId == me && m.Role != InstitutionTeachersController.TeacherRole)
            .Select(m => m.StudyGroupId).ToListAsync();
        if (myGroups.Count == 0) return Ok(new { data = Array.Empty<object>(), success = true });

        var all = await _db.PrepaMockContests.AsNoTracking().Include(c => c.Papers).Where(c => !c.IsDeleted)
            .OrderByDescending(c => c.CreatedAt).Take(200).ToListAsync();
        var data = new List<object>();
        foreach (var c in all.Where(c => c.GroupIdList().Intersect(myGroups).Any()).Take(30))
        {
            var papers = c.Papers.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).ToList();
            object? result = null;
            if (c.ResultsPublishedAt != null)
            {
                var ids = (await CandidatesAsync(c.GroupIdList())).Select(x => x.UserId).ToList();
                var scored = await ScoreAsync(c, ids);
                var row = scored.Rows.FirstOrDefault(r => r.StudentId == me);
                if (row != null)
                {
                    result = new
                    {
                        row.Average, row.Rank, row.Status, row.Admissible, row.Eliminated,
                        ranked = scored.Rows.Count(r => r.Status == "ranked"),
                        admissibleCount = scored.Admissible, admissionBar = scored.AdmissionBar,
                        marks = row.Papers.Select(x => new { paperId = x.PaperId, mark = x.Mark, absent = x.Absent }),
                    };
                }
            }
            data.Add(new
            {
                c.Id, c.PublicId, c.Title, c.CreatedAt, published = c.ResultsPublishedAt != null, c.AdmitCount, c.PassMark,
                papers = papers.Select(p => new { p.Id, p.Subject, p.Coefficient, online = p.MockExamId != null }),
                result,
            });
        }
        return Ok(new { data, success = true });
    }

    private void NotifyCandidates(IReadOnlyList<int> userIds, LocalizedText title, LocalizedText message, int contestId)
    {
        if (userIds.Count == 0) return;
        var scopes = _scopes;
        var logger = _logger;
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            var ntfy = scope.ServiceProvider.GetRequiredService<INtfyService>();
            var db = scope.ServiceProvider.GetService<ApplicationDbContext>();
            foreach (var id in userIds)
            {
                try
                {
                    await ntfy.PublishLocalizedAsync(db, $"winplus-user-{id}", title, message, userId: id,
                        type: "PrepaMockContest", relatedEntityType: "PrepaMockContest", relatedEntityId: contestId);
                }
                catch (Exception ex) { logger.LogWarning(ex, "Concours blanc {ContestId} non notifié à {UserId}", contestId, id); }
            }
        });
    }
}
