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
/// Séances, appel et compte rendu (03/12/2026, lot 2 du chantier des trois modes, étapes 6 et 7) : d'abord pour
/// les groupes de tutorat, mais commun aux trois modes (l'école s'en sert pour son appel).
///
/// GET    /api/institution/sessions?groupId=&amp;from=&amp;to=   séances d'un groupe (ou de tous ses groupes)
/// POST   /api/institution/sessions                         créer une séance, ou une série hebdomadaire (repeatWeeks)
/// GET    /api/institution/sessions/{id}                    séance et feuille d'appel (élèves du groupe)
/// PUT    /api/institution/sessions/{id}                    déplacer, changer la durée ou le thème
/// DELETE /api/institution/sessions/{id}                    retirer une séance
/// PUT    /api/institution/sessions/{id}/attendance         enregistrer l'appel ; parents prévenus des absences
/// PUT    /api/institution/sessions/{id}/report             compte rendu (vu, travail donné) ; envoi aux parents
/// GET    /api/institution/sessions/mine?childId=           séances de l'élève (ou de l'enfant du parent)
///
/// Gestion : un compte de l'établissement du groupe, ou un professeur affecté au groupe.
/// </summary>
[ApiController]
[Route("api/institution/sessions")]
[Authorize]
public class InstitutionSessionsController : ControllerBase
{
    public const int MaxRepeatWeeks = 26;

    private readonly ApplicationDbContext _db;
    private readonly ILogger<InstitutionSessionsController> _logger;
    private readonly IServiceScopeFactory _scopes;

    public InstitutionSessionsController(ApplicationDbContext db, ILogger<InstitutionSessionsController> logger, IServiceScopeFactory scopes)
    {
        _db = db;
        _logger = logger;
        _scopes = scopes;
    }

    public record CreateSessionRequest(int StudyGroupId, DateTime StartsAt, int DurationMinutes = 60, string? Topic = null, int RepeatWeeks = 0);
    public record UpdateSessionRequest(DateTime? StartsAt, int? DurationMinutes, string? Topic);
    public record AttendanceItem(int StudentId, string Status, string? Note);
    public record AttendanceRequest(List<AttendanceItem> Items);
    public record ReportRequest(string? Report, string? HomeworkText, bool Send = false);

    /// <summary>Établissement du groupe, si le compte connecté peut le gérer (compte établissement ou professeur affecté).</summary>
    private async Task<int?> ManagedInstitutionAsync(int groupId)
    {
        var me = User.GetUserId();
        var role = User.GetUserRole();
        var group = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == groupId && g.IsActive)
            .Select(g => new { g.OwnerId, OwnerInstitution = g.Owner != null ? g.Owner.InstitutionId : null }).FirstOrDefaultAsync();
        if (group?.OwnerInstitution is not int iid) return null;
        if (role == "institution")
        {
            var mine = await _db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.InstitutionId).FirstOrDefaultAsync();
            return mine == iid ? iid : null;
        }
        if (role == "teacher")
        {
            var assigned = await _db.StudyGroupMembers.AsNoTracking()
                .AnyAsync(m => m.StudyGroupId == groupId && m.UserId == me && m.Role == InstitutionTeachersController.TeacherRole);
            return assigned ? iid : null;
        }
        return null;
    }

    /// <summary>Élèves du groupe dont le rattachement est accepté (consentement, audit du 30/11).</summary>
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

    private async Task<ClassSession?> LoadManagedAsync(string idRef, bool track = true)
    {
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ClassSessions) is not { } id) return null;
        var q = track ? _db.ClassSessions.AsQueryable() : _db.ClassSessions.AsNoTracking();
        var s = await q.FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted);
        if (s == null || await ManagedInstitutionAsync(s.StudyGroupId) != s.InstitutionId) return null;
        return s;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? groupId = null, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        var me = User.GetUserId();
        var role = User.GetUserRole();
        List<int> groupIds;
        if (groupId is int g)
        {
            if (await ManagedInstitutionAsync(g) == null) return NotFound(new { error = "Groupe introuvable." });
            groupIds = new() { g };
        }
        else if (role == "institution")
        {
            var iid = await _db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.InstitutionId).FirstOrDefaultAsync();
            if (iid == null) return Forbid();
            var accounts = await _db.Users.AsNoTracking().Where(u => u.InstitutionId == iid && u.Role == "institution").Select(u => u.Id).ToListAsync();
            groupIds = await _db.StudyGroups.AsNoTracking().Where(x => accounts.Contains(x.OwnerId) && x.IsActive).Select(x => x.Id).ToListAsync();
        }
        else if (role == "teacher")
        {
            groupIds = await _db.StudyGroupMembers.AsNoTracking()
                .Where(m => m.UserId == me && m.Role == InstitutionTeachersController.TeacherRole).Select(m => m.StudyGroupId).ToListAsync();
        }
        else return Forbid();

        var start = from ?? DateTime.UtcNow.AddDays(-30);
        var end = to ?? DateTime.UtcNow.AddDays(60);
        var rows = await _db.ClassSessions.AsNoTracking()
            .Where(s => !s.IsDeleted && groupIds.Contains(s.StudyGroupId) && s.StartsAt >= start && s.StartsAt <= end)
            .OrderBy(s => s.StartsAt).Take(500)
            .Select(s => new
            {
                s.Id, s.PublicId, s.StudyGroupId, groupName = s.StudyGroup != null ? s.StudyGroup.Name : null,
                s.StartsAt, s.DurationMinutes, s.Topic, s.ReportSentAt,
                hasReport = s.Report != null,
                present = s.Attendance.Count(a => a.Status == AttendanceStatuses.Present || a.Status == AttendanceStatuses.Late),
                absent = s.Attendance.Count(a => a.Status == AttendanceStatuses.Absent || a.Status == AttendanceStatuses.Excused),
                taken = s.Attendance.Any(),
            })
            .ToListAsync();
        return Ok(new { data = rows, success = true });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSessionRequest req)
    {
        if (await ManagedInstitutionAsync(req.StudyGroupId) is not int iid) return NotFound(new { error = "Groupe introuvable." });
        if (req.DurationMinutes is < 15 or > 480) return BadRequest(new { error = "Durée entre 15 minutes et 8 heures." });
        if (req.RepeatWeeks is < 0 or > MaxRepeatWeeks) return BadRequest(new { error = $"Répétition limitée à {MaxRepeatWeeks} semaines." });
        var topic = string.IsNullOrWhiteSpace(req.Topic) ? null : req.Topic.Trim();
        if (topic is { Length: > 200 }) topic = topic[..200];
        var me = User.GetUserId();
        var startsAt = DateTime.SpecifyKind(req.StartsAt, DateTimeKind.Utc);
        var created = new List<ClassSession>();
        for (var w = 0; w <= req.RepeatWeeks; w++)
        {
            created.Add(new ClassSession
            {
                InstitutionId = iid, StudyGroupId = req.StudyGroupId, StartsAt = startsAt.AddDays(7 * w),
                DurationMinutes = req.DurationMinutes, Topic = topic, CreatedByUserId = me,
            });
        }
        _db.ClassSessions.AddRange(created);
        await _db.SaveChangesAsync();
        return Ok(new { data = new { created = created.Count, ids = created.Select(c => c.Id) }, success = true });
    }

    [HttpGet("{id:entityref}")]
    public async Task<IActionResult> Get([FromRoute(Name = "id")] string idRef)
    {
        var s = await LoadManagedAsync(idRef, track: false);
        if (s == null) return NotFound(new { error = "Séance introuvable." });
        var roster = await RosterAsync(s.StudyGroupId, s.InstitutionId);
        var marks = await _db.ClassAttendance.AsNoTracking().Where(a => a.ClassSessionId == s.Id).ToListAsync();
        var groupName = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == s.StudyGroupId).Select(g => g.Name).FirstOrDefaultAsync();
        return Ok(new
        {
            data = new
            {
                s.Id, s.PublicId, s.StudyGroupId, groupName, s.StartsAt, s.DurationMinutes, s.Topic,
                s.Report, s.HomeworkText, s.ReportSentAt,
                students = roster.Select(r =>
                {
                    var m = marks.FirstOrDefault(x => x.StudentId == r.Id);
                    return new { studentId = r.Id, name = r.Name, status = m?.Status, note = m?.Note };
                }),
            },
            success = true,
        });
    }

    [HttpPut("{id:entityref}")]
    public async Task<IActionResult> Update([FromRoute(Name = "id")] string idRef, [FromBody] UpdateSessionRequest req)
    {
        var s = await LoadManagedAsync(idRef);
        if (s == null) return NotFound(new { error = "Séance introuvable." });
        if (req.DurationMinutes is int d)
        {
            if (d is < 15 or > 480) return BadRequest(new { error = "Durée entre 15 minutes et 8 heures." });
            s.DurationMinutes = d;
        }
        if (req.StartsAt is DateTime at) s.StartsAt = DateTime.SpecifyKind(at, DateTimeKind.Utc);
        if (req.Topic != null) s.Topic = string.IsNullOrWhiteSpace(req.Topic) ? null : req.Topic.Trim()[..Math.Min(200, req.Topic.Trim().Length)];
        s.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    [HttpDelete("{id:entityref}")]
    public async Task<IActionResult> Delete([FromRoute(Name = "id")] string idRef)
    {
        var s = await LoadManagedAsync(idRef);
        if (s == null) return NotFound(new { error = "Séance introuvable." });
        s.IsDeleted = true;
        s.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    [HttpPut("{id:entityref}/attendance")]
    public async Task<IActionResult> Attendance([FromRoute(Name = "id")] string idRef, [FromBody] AttendanceRequest req)
    {
        var s = await LoadManagedAsync(idRef);
        if (s == null) return NotFound(new { error = "Séance introuvable." });
        if (req.Items == null || req.Items.Count == 0) return BadRequest(new { error = "Aucun élève dans l'appel." });
        if (req.Items.Any(i => !AttendanceStatuses.All.Contains(i.Status)))
            return BadRequest(new { error = "Statut de présence invalide : present, late, absent ou excused." });
        var roster = (await RosterAsync(s.StudyGroupId, s.InstitutionId)).Select(r => r.Id).ToHashSet();
        if (req.Items.Any(i => !roster.Contains(i.StudentId)))
            return BadRequest(new { error = "Un élève de l'appel n'appartient pas au groupe." });

        var me = User.GetUserId();
        var now = DateTime.UtcNow;
        var existing = await _db.ClassAttendance.Where(a => a.ClassSessionId == s.Id).ToListAsync();
        var toNotify = new List<int>();
        foreach (var item in req.Items.GroupBy(i => i.StudentId).Select(g => g.Last()))
        {
            var row = existing.FirstOrDefault(a => a.StudentId == item.StudentId);
            if (row == null)
            {
                row = new ClassAttendance { ClassSessionId = s.Id, StudentId = item.StudentId };
                _db.ClassAttendance.Add(row);
            }
            row.Status = item.Status;
            row.Note = string.IsNullOrWhiteSpace(item.Note) ? null : item.Note.Trim()[..Math.Min(500, item.Note.Trim().Length)];
            row.RecordedByUserId = me;
            row.RecordedAt = now;
            if (item.Status == AttendanceStatuses.Absent && row.ParentsNotifiedAt == null)
            {
                row.ParentsNotifiedAt = now;
                toNotify.Add(item.StudentId);
            }
        }
        await _db.SaveChangesAsync();

        // Parents prévenus le jour même, une seule fois par séance et par élève (absence non justifiée).
        var groupName = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == s.StudyGroupId).Select(g => g.Name).FirstOrDefaultAsync() ?? "";
        var whenFr = $"{s.StartsAt.AddHours(1):dd/MM à HH\\hmm}";
        var whenEn = $"{s.StartsAt.AddHours(1):dd/MM 'at' HH:mm}";
        InstitutionParentNotices.NotifyParents(_scopes, _logger, toNotify, child =>
        {
            var c = InstitutionParentNotices.Child(child);
            return (new($"Absence de {c.Fr}", $"{c.En} was absent"),
                new($"{c.Fr} était absent(e) à la séance du {whenFr} ({groupName}).",
                    $"{c.En} was absent from the session on {whenEn} ({groupName})."));
        }, "ClassAttendance", "ClassSession", s.Id);
        return Ok(new { data = new { recorded = req.Items.Count, parentsNotified = toNotify.Count }, success = true });
    }

    [HttpPut("{id:entityref}/report")]
    public async Task<IActionResult> Report([FromRoute(Name = "id")] string idRef, [FromBody] ReportRequest req)
    {
        var s = await LoadManagedAsync(idRef);
        if (s == null) return NotFound(new { error = "Séance introuvable." });
        if (req.Report != null) s.Report = string.IsNullOrWhiteSpace(req.Report) ? null : req.Report.Trim()[..Math.Min(4000, req.Report.Trim().Length)];
        if (req.HomeworkText != null) s.HomeworkText = string.IsNullOrWhiteSpace(req.HomeworkText) ? null : req.HomeworkText.Trim()[..Math.Min(2000, req.HomeworkText.Trim().Length)];
        var sent = false;
        if (req.Send)
        {
            if (string.IsNullOrWhiteSpace(s.Report)) return BadRequest(new { error = "Écrivez le compte rendu avant de l'envoyer." });
            if (s.ReportSentAt != null) return Conflict(new { error = "Compte rendu déjà envoyé aux parents." });
            s.ReportSentAt = DateTime.UtcNow;
            sent = true;
        }
        s.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        if (sent)
        {
            // Une notification par parent et par enfant présent au groupe (le détail se lit dans l'espace parent).
            var roster = (await RosterAsync(s.StudyGroupId, s.InstitutionId)).Select(r => r.Id).ToList();
            var topic = s.Topic;
            var whenFr = $"{s.StartsAt.AddHours(1):dd/MM}";
            InstitutionParentNotices.NotifyParents(_scopes, _logger, roster, child =>
            {
                var c = InstitutionParentNotices.Child(child);
                return (new($"Compte rendu de séance · {c.Fr}", $"Session report · {c.En}"),
                    new($"Le compte rendu de la séance du {whenFr}{(topic != null ? $" ({topic})" : "")} est disponible dans l'espace parent.",
                        $"The report of the {whenFr} session{(topic != null ? $" ({topic})" : "")} is available in the parent space."));
            }, "ClassSessionReport", "ClassSession", s.Id);
        }
        return Ok(new { data = new { s.ReportSentAt }, success = true });
    }

    /// <summary>Séances de l'élève (ou de l'enfant d'un parent relié, ?childId=) : 30 jours passés, 30 jours à venir.</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] string? childId = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });
        var groupIds = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.UserId == me && m.Role != InstitutionTeachersController.TeacherRole).Select(m => m.StudyGroupId).ToListAsync();
        if (groupIds.Count == 0) return Ok(new { data = Array.Empty<object>(), success = true });
        var start = DateTime.UtcNow.AddDays(-30);
        var end = DateTime.UtcNow.AddDays(30);
        var rows = await _db.ClassSessions.AsNoTracking()
            .Where(s => !s.IsDeleted && groupIds.Contains(s.StudyGroupId) && s.StartsAt >= start && s.StartsAt <= end)
            .OrderByDescending(s => s.StartsAt).Take(60)
            .Select(s => new
            {
                s.Id, s.PublicId, groupName = s.StudyGroup != null ? s.StudyGroup.Name : null, s.StartsAt, s.DurationMinutes, s.Topic,
                report = s.ReportSentAt != null ? s.Report : null,
                homeworkText = s.ReportSentAt != null ? s.HomeworkText : null,
                status = s.Attendance.Where(a => a.StudentId == me).Select(a => a.Status).FirstOrDefault(),
                note = s.ReportSentAt != null ? s.Attendance.Where(a => a.StudentId == me).Select(a => a.Note).FirstOrDefault() : null,
            })
            .ToListAsync();
        return Ok(new { data = rows, success = true });
    }
}
