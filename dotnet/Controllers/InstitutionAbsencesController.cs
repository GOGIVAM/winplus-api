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
/// Appel et absences du mode École (07/12/2026, lot 4 étape 14) : registre cumulé des absences par-dessus l'appel
/// par séance du lot 2 (ClassAttendance). Comptage par séance. Une absence 'absent' peut être justifiée a posteriori
/// (JustifiedAt + motif) ; 'excused' = justifiée dès l'appel. S'appuie sur SQL_AbsenceJustifications.
///
/// GET /api/institution/absences?groupId=&amp;from=&amp;to=       registre d'une classe (par élève : présences, retards, absences justifiées/non ; détail)
/// PUT /api/institution/absences/justify                    justifier ou annuler une absence : { sessionRef, studentId, justified, reason }
/// GET /api/institution/absences/mine?childId=&amp;from=&amp;to=  absences cumulées de l'élève (ou de l'enfant du parent)
///
/// Écriture : compte de l'établissement propriétaire de la classe (les professeurs viendront à l'étape 15b).
/// Sans from/to, la fenêtre est l'année scolaire active (sinon tout l'historique).
/// </summary>
[ApiController]
[Route("api/institution/absences")]
[Authorize]
public class InstitutionAbsencesController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public InstitutionAbsencesController(ApplicationDbContext db) => _db = db;

    public record JustifyRequest(string SessionRef, int StudentId, bool Justified, string? Reason);

    private static bool IsAbsence(ClassAttendance a) =>
        a.Status == AttendanceStatuses.Absent || a.Status == AttendanceStatuses.Excused;

    private static bool IsJustified(ClassAttendance a) =>
        a.Status == AttendanceStatuses.Excused || a.JustifiedAt != null;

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

    /// <summary>Fenêtre de comptage : from/to explicites, sinon l'année scolaire active (StartsOn/EndsOn), sinon tout.</summary>
    private async Task<(DateTime? From, DateTime? To, string? Year)> WindowAsync(int iid, DateTime? from, DateTime? to)
    {
        if (from != null || to != null)
            return (from != null ? DateTime.SpecifyKind(from.Value, DateTimeKind.Utc) : null,
                    to != null ? DateTime.SpecifyKind(to.Value, DateTimeKind.Utc) : null, null);
        var y = await _db.SchoolYears.AsNoTracking()
            .Where(sy => sy.InstitutionId == iid && sy.Status == SchoolYearStatuses.Active && !sy.IsDeleted)
            .Select(sy => new { sy.Label, sy.StartsOn, sy.EndsOn }).FirstOrDefaultAsync();
        if (y == null) return (null, null, null);
        return (y.StartsOn, y.EndsOn, y.Label);
    }

    /// <summary>Registre des absences d'une classe sur la fenêtre : totaux par élève et détail des absences.</summary>
    [HttpGet]
    public async Task<IActionResult> Register([FromQuery] int groupId, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        if (await ManagedInstitutionAsync(groupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        var (winFrom, winTo, year) = await WindowAsync(iid, from, to);
        var roster = await RosterAsync(groupId, iid);
        var rosterIds = roster.Select(r => r.Id).ToHashSet();
        var names = roster.ToDictionary(r => r.Id, r => r.Name);

        var sessions = await _db.ClassSessions.AsNoTracking()
            .Where(s => !s.IsDeleted && s.StudyGroupId == groupId
                     && (winFrom == null || s.StartsAt >= winFrom) && (winTo == null || s.StartsAt <= winTo))
            .Select(s => new { s.Id, s.PublicId, s.StartsAt, s.Topic })
            .ToListAsync();
        var sessionIds = sessions.Select(s => s.Id).ToList();
        var sessionById = sessions.ToDictionary(s => s.Id);

        var marks = sessionIds.Count == 0
            ? new List<ClassAttendance>()
            : await _db.ClassAttendance.AsNoTracking()
                .Where(a => sessionIds.Contains(a.ClassSessionId) && rosterIds.Contains(a.StudentId))
                .ToListAsync();

        var students = roster.Select(r =>
        {
            var mine = marks.Where(m => m.StudentId == r.Id).ToList();
            var absences = mine.Where(IsAbsence).ToList();
            var justified = absences.Count(IsJustified);
            return new
            {
                studentId = r.Id,
                name = r.Name,
                present = mine.Count(m => m.Status == AttendanceStatuses.Present),
                late = mine.Count(m => m.Status == AttendanceStatuses.Late),
                absences = absences.Count,
                justified,
                unjustified = absences.Count - justified,
            };
        }).ToList();

        var detail = marks.Where(IsAbsence)
            .OrderByDescending(m => sessionById.TryGetValue(m.ClassSessionId, out var s) ? s.StartsAt : DateTime.MinValue)
            .Take(300)
            .Select(m =>
            {
                sessionById.TryGetValue(m.ClassSessionId, out var s);
                return new
                {
                    sessionRef = s?.PublicId,
                    studentId = m.StudentId,
                    studentName = names.TryGetValue(m.StudentId, out var n) ? n : null,
                    date = s?.StartsAt,
                    topic = s?.Topic,
                    status = m.Status,
                    justified = IsJustified(m),
                    justifiedAt = m.JustifiedAt,
                    reason = m.JustificationReason,
                    note = m.Note,
                };
            }).ToList();

        return Ok(new { data = new { year, from = winFrom, to = winTo, sessions = sessions.Count, students, detail }, success = true });
    }

    /// <summary>Justifie une absence a posteriori (ou annule la justification).</summary>
    [HttpPut("justify")]
    public async Task<IActionResult> Justify([FromBody] JustifyRequest req)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.SessionRef)) return BadRequest(new { error = "Séance manquante." });
        if (await HttpContext.ResolveRefAsync(req.SessionRef, db => db.ClassSessions) is not { } sessionId)
            return NotFound(new { error = "Séance introuvable." });
        var session = await _db.ClassSessions.FirstOrDefaultAsync(s => s.Id == sessionId && !s.IsDeleted);
        if (session == null) return NotFound(new { error = "Séance introuvable." });
        if (await ManagedInstitutionAsync(session.StudyGroupId) != session.InstitutionId)
            return NotFound(new { error = "Séance introuvable." });

        var row = await _db.ClassAttendance.FirstOrDefaultAsync(a => a.ClassSessionId == sessionId && a.StudentId == req.StudentId);
        if (row == null) return NotFound(new { error = "Appel introuvable pour cet élève." });
        if (!IsAbsence(row)) return BadRequest(new { error = "Seule une absence peut être justifiée." });

        if (req.Justified)
        {
            var reason = req.Reason?.Trim();
            row.JustifiedAt = DateTime.UtcNow;
            row.JustifiedByUserId = User.GetUserId();
            row.JustificationReason = string.IsNullOrEmpty(reason) ? null : reason[..Math.Min(300, reason.Length)];
        }
        else
        {
            row.JustifiedAt = null;
            row.JustifiedByUserId = null;
            row.JustificationReason = null;
        }
        await _db.SaveChangesAsync();
        return Ok(new { data = new { justified = req.Justified, reason = row.JustificationReason }, success = true });
    }

    /// <summary>Absences cumulées de l'élève (ou de l'enfant d'un parent relié, ?childId=), par classe.</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] string? childId = null, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });

        var groupIds = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.UserId == me && m.Role != InstitutionTeachersController.TeacherRole).Select(m => m.StudyGroupId).ToListAsync();
        var attach = await _db.InstitutionStudents.AsNoTracking()
            .Where(s => s.StudentId == me && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
            .Select(s => s.InstitutionId).FirstOrDefaultAsync();
        if (groupIds.Count == 0 || attach == 0)
            return Ok(new { data = new { year = (string?)null, from = (DateTime?)null, to = (DateTime?)null, classes = Array.Empty<object>() }, success = true });

        var (winFrom, winTo, year) = await WindowAsync(attach, from, to);
        var sessions = await _db.ClassSessions.AsNoTracking()
            .Where(s => !s.IsDeleted && groupIds.Contains(s.StudyGroupId)
                     && (winFrom == null || s.StartsAt >= winFrom) && (winTo == null || s.StartsAt <= winTo))
            .Select(s => new { s.Id, s.StudyGroupId, groupName = s.StudyGroup != null ? s.StudyGroup.Name : null, s.StartsAt, s.Topic })
            .ToListAsync();
        var sessionIds = sessions.Select(s => s.Id).ToList();
        var sessionById = sessions.ToDictionary(s => s.Id);

        var marks = sessionIds.Count == 0
            ? new List<ClassAttendance>()
            : await _db.ClassAttendance.AsNoTracking()
                .Where(a => sessionIds.Contains(a.ClassSessionId) && a.StudentId == me).ToListAsync();

        var classes = sessions.GroupBy(s => s.StudyGroupId).Select(g =>
        {
            var gSessionIds = g.Select(s => s.Id).ToHashSet();
            var mine = marks.Where(m => gSessionIds.Contains(m.ClassSessionId)).ToList();
            var absences = mine.Where(IsAbsence).ToList();
            var justified = absences.Count(IsJustified);
            return new
            {
                groupId = g.Key,
                groupName = g.Select(s => s.groupName).FirstOrDefault(),
                present = mine.Count(m => m.Status == AttendanceStatuses.Present),
                late = mine.Count(m => m.Status == AttendanceStatuses.Late),
                absences = absences.Count,
                justified,
                unjustified = absences.Count - justified,
                detail = absences
                    .OrderByDescending(m => sessionById.TryGetValue(m.ClassSessionId, out var s) ? s.StartsAt : DateTime.MinValue)
                    .Take(100)
                    .Select(m =>
                    {
                        sessionById.TryGetValue(m.ClassSessionId, out var s);
                        return new
                        {
                            date = s?.StartsAt,
                            topic = s?.Topic,
                            status = m.Status,
                            justified = IsJustified(m),
                            reason = m.JustificationReason,
                        };
                    }).ToList(),
            };
        }).ToList();

        return Ok(new { data = new { year, from = winFrom, to = winTo, classes }, success = true });
    }
}
