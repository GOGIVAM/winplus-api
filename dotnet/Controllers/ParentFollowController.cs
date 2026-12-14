using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Utils;

namespace Backend.Controllers;

public record ParentReportRequestCreate(string TutorId, string? Message);
public record ParentReportRequestAnswer(string? Content);
public record ParentReportRequestDecline(string? Reason);
internal sealed record SessionData(Guid PublicId, int TutorProfileId, string? Subject, DateOnly SessionDate, TimeSpan StartTime,
    TimeSpan EndTime, string Mode, string Status, string? SummaryText);

/// <summary>
/// Suivi détaillé de l'enfant par le parent (14/12/2026) :
///   * formations en ligne leçon par leçon (faites, temps passé, quiz, prochaine leçon) ;
///   * tuteurs qui suivent l'enfant (séances passées et à venir, comptes rendus) ;
///   * demande de rapport au tuteur, à laquelle le tuteur répond depuis son tableau de bord.
/// Toutes les routes parent vérifient le lien parent-enfant accepté ; les routes tuteur ne
/// montrent que les demandes adressées au compte connecté.
/// </summary>
[ApiController]
[Authorize]
public class ParentFollowController : ControllerBase
{
    private static readonly string[] SessionStatuses = { "confirmed", "completed", "disputed" };
    private static readonly string[] EngagementStatuses =
        { TutorEngagementStatuses.Active, TutorEngagementStatuses.Completed, TutorEngagementStatuses.PendingTutorApproval };

    private readonly ApplicationDbContext _db;
    private readonly ILogger<ParentFollowController> _logger;

    public ParentFollowController(ApplicationDbContext db, ILogger<ParentFollowController> logger)
    {
        _db = db;
        _logger = logger;
    }

    private static string FullName(User? u) =>
        u == null ? "" : $"{u.FirstName} {u.LastName}".Trim();

    /// <summary>Enfant de la route, si le parent connecté lui est lié (lien accepté).</summary>
    private async Task<int?> LinkedChildAsync(string childRef)
    {
        if (await HttpContext.ResolveUserRefAsync(childRef) is not { } childId) return null;
        var parentId = User.GetUserId();
        var linked = await _db.ParentStudentLinks.AnyAsync(l => l.ParentId == parentId && l.StudentId == childId && l.Status == "accepted");
        return linked ? childId : null;
    }

    /// <summary>Profils tuteurs qui suivent l'enfant : séance, accompagnement ou attribution active.</summary>
    private async Task<List<int>> TutorProfileIdsForChildAsync(int childId)
    {
        var fromBookings = await _db.TutorBookings
            .Where(b => b.StudentUserId == childId && SessionStatuses.Contains(b.Status))
            .Select(b => b.TutorProfileId).Distinct().ToListAsync();
        var fromEngagements = await _db.TutorEngagements
            .Where(e => e.StudentUserId == childId && EngagementStatuses.Contains(e.Status))
            .Select(e => e.TutorProfileId).Distinct().ToListAsync();
        var fromAssignments = await _db.TutorAssignmentBeneficiaries
            .Where(b => b.StudentUserId == childId && b.TutorAssignment!.Status == TutorAssignmentStatuses.Active)
            .Select(b => b.TutorAssignment!.TutorProfileId).Distinct().ToListAsync();
        return fromBookings.Concat(fromEngagements).Concat(fromAssignments).Distinct().ToList();
    }

    // ── Formations en ligne ─────────────────────────────────────────────────

    [HttpGet("api/parent/children/{childId:entityref}/follow/courses")]
    [Authorize(Policy = "ParentOnly")]
    public async Task<IActionResult> GetCourses([FromRoute] string childId)
    {
        if (await LinkedChildAsync(childId) is not { } child) return Forbid();

        var enrollments = await _db.CourseEnrollments.AsNoTracking()
            .Where(e => e.UserId == child && e.IsActive)
            .Select(e => new
            {
                e.CourseId, e.EnrolledAt, e.LastAccessedAt, e.CompletedAt, e.ProgressPercent, e.CertificateUrl,
                e.Course.Title, e.Course.ThumbnailUrl, e.Course.Category, e.Course.Level,
                Instructor = e.Course.Instructor.FirstName + " " + e.Course.Instructor.LastName,
            })
            .ToListAsync();
        if (enrollments.Count == 0) return Ok(new { courses = Array.Empty<object>() });

        var courseIds = enrollments.Select(e => e.CourseId).ToList();
        var lessons = await _db.CourseLessons.AsNoTracking()
            .Where(l => courseIds.Contains(l.CourseId) && l.IsPublished)
            .Select(l => new
            {
                l.Id, l.CourseId, l.Title, l.LessonType, l.VideoDurationSec, l.QuizId, l.Position,
                SectionId = l.Section.Id, SectionTitle = l.Section.Title, SectionPosition = l.Section.Position,
            })
            .ToListAsync();
        var progress = await _db.LessonProgress.AsNoTracking()
            .Where(p => p.UserId == child && courseIds.Contains(p.CourseId))
            .ToListAsync();
        var quizIds = lessons.Where(l => l.QuizId != null).Select(l => l.QuizId!.Value).Distinct().ToList();
        var attempts = await _db.QuizAttempts.AsNoTracking()
            .Where(a => a.UserId == child && quizIds.Contains(a.QuizId))
            .Select(a => new { a.QuizId, a.Score, a.Passed, a.CompletedAt, a.TimeSpentSeconds })
            .ToListAsync();

        var byLesson = progress.GroupBy(p => p.LessonId).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.UpdatedAt).First());
        var byQuiz = attempts.GroupBy(a => a.QuizId).ToDictionary(g => g.Key, g => g.ToList());

        var courses = enrollments.Select(e =>
        {
            var ls = lessons.Where(l => l.CourseId == e.CourseId)
                .OrderBy(l => l.SectionPosition).ThenBy(l => l.Position).ToList();
            var lessonRows = ls.Select(l =>
            {
                byLesson.TryGetValue(l.Id, out var p);
                var tries = l.QuizId is { } qid && byQuiz.TryGetValue(qid, out var q) ? q : null;
                return new
                {
                    l.Id, l.SectionId, l.Title, type = l.LessonType, durationSec = l.VideoDurationSec,
                    isCompleted = p?.IsCompleted ?? false,
                    completedAt = p?.CompletedAt,
                    watchTimeSec = p?.WatchTimeSec ?? 0,
                    lastSeenAt = p?.UpdatedAt,
                    quiz = tries == null ? null : new
                    {
                        attempts = tries.Count,
                        bestScore = tries.Max(t => t.Score),
                        lastScore = tries.OrderByDescending(t => t.CompletedAt).First().Score,
                        passed = tries.Any(t => t.Passed),
                        lastAt = tries.Max(t => t.CompletedAt),
                    },
                };
            }).ToList();

            var total = lessonRows.Count;
            var done = lessonRows.Count(l => l.isCompleted);
            var quizRows = lessonRows.Where(l => l.quiz != null).ToList();
            var lastActivity = lessonRows.Select(l => l.lastSeenAt).Concat(quizRows.Select(l => (DateTime?)l.quiz!.lastAt))
                .Append(e.LastAccessedAt).Where(d => d != null).DefaultIfEmpty(null).Max();
            var next = lessonRows.FirstOrDefault(l => !l.isCompleted);

            return new
            {
                id = e.CourseId, e.Title, e.ThumbnailUrl, e.Category, e.Level, instructorName = e.Instructor.Trim(),
                e.EnrolledAt, e.CompletedAt, e.CertificateUrl,
                lastActivityAt = lastActivity,
                progressPercent = total > 0 ? (int)Math.Round(done * 100.0 / total) : (int)Math.Round(e.ProgressPercent),
                lessonsTotal = total,
                lessonsDone = done,
                watchTimeSec = lessonRows.Sum(l => l.watchTimeSec),
                quizzesTaken = quizRows.Count,
                quizzesPassed = quizRows.Count(l => l.quiz!.passed),
                quizAverage = quizRows.Count > 0 ? Math.Round(quizRows.Average(l => (double)l.quiz!.bestScore)) : (double?)null,
                nextLesson = next == null ? null : new { next.Id, next.Title, next.type },
                sections = ls.GroupBy(l => new { l.SectionId, l.SectionTitle, l.SectionPosition })
                    .OrderBy(g => g.Key.SectionPosition)
                    .Select(g => new
                    {
                        id = g.Key.SectionId, title = g.Key.SectionTitle,
                        lessons = lessonRows.Where(r => r.SectionId == g.Key.SectionId).ToList(),
                    }).ToList(),
            };
        })
        .OrderByDescending(c => c.lastActivityAt ?? c.EnrolledAt)
        .ToList();

        return Ok(new { courses });
    }

    // ── Tuteurs ─────────────────────────────────────────────────────────────

    [HttpGet("api/parent/children/{childId:entityref}/follow/tutors")]
    [Authorize(Policy = "ParentOnly")]
    public async Task<IActionResult> GetTutors([FromRoute] string childId)
    {
        if (await LinkedChildAsync(childId) is not { } child) return Forbid();
        var parentId = User.GetUserId();

        var profileIds = await TutorProfileIdsForChildAsync(child);
        if (profileIds.Count == 0) return Ok(new { tutors = Array.Empty<object>() });

        var profiles = await _db.TutorProfiles.AsNoTracking()
            .Where(p => profileIds.Contains(p.Id))
            .Select(p => new { p.Id, p.PublicId, p.UserId, p.Title, p.User!.FirstName, p.User.LastName, p.User.AvatarUrl })
            .ToListAsync();

        var sessions = await _db.TutorBookings.AsNoTracking()
            .Where(b => b.StudentUserId == child && profileIds.Contains(b.TutorProfileId) && SessionStatuses.Contains(b.Status))
            .Select(b => new SessionData(b.PublicId, b.TutorProfileId, b.Subject, b.SessionDate, b.StartTime, b.EndTime, b.Mode, b.Status, b.SummaryText))
            .ToListAsync();
        var engagements = await _db.TutorEngagements.AsNoTracking()
            .Where(e => e.StudentUserId == child && profileIds.Contains(e.TutorProfileId) && EngagementStatuses.Contains(e.Status))
            .Select(e => new { e.TutorProfileId, e.Subject, e.StartDate, e.EndDate, e.Weeks, e.Status, e.Mode })
            .ToListAsync();
        var tutorUserIds = profiles.Select(p => p.UserId).ToList();
        var requests = await _db.ParentReportRequests.AsNoTracking()
            .Where(r => r.ParentId == parentId && r.ChildId == child && tutorUserIds.Contains(r.TutorUserId))
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new { r.Id, r.TutorUserId, r.Message, r.Status, r.CreatedAt, r.AnsweredAt, r.DeclineReason, r.ReportId })
            .ToListAsync();
        var reportIds = requests.Where(r => r.ReportId != null).Select(r => r.ReportId!.Value).ToList();
        var reports = reportIds.Count == 0 ? new Dictionary<int, string?>() : await _db.ParentReports.AsNoTracking()
            .Where(r => reportIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Content);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var tutors = profiles.Select(p =>
        {
            var mine = sessions.Where(s => s.TutorProfileId == p.Id).ToList();
            var past = mine.Where(s => s.Status != "confirmed" || s.SessionDate < today)
                .OrderByDescending(s => s.SessionDate).ThenByDescending(s => s.StartTime).ToList();
            var upcoming = mine.Where(s => s.Status == "confirmed" && s.SessionDate >= today)
                .OrderBy(s => s.SessionDate).ThenBy(s => s.StartTime).ToList();
            static object Row(SessionData s) => new
            {
                id = s.PublicId, subject = s.Subject, date = s.SessionDate, start = s.StartTime.ToString(@"hh\:mm"),
                end = s.EndTime.ToString(@"hh\:mm"), mode = s.Mode, status = s.Status, summary = s.SummaryText,
            };
            var hours = past.Where(s => s.Status == "completed").Sum(s => (s.EndTime - s.StartTime).TotalHours);
            return new
            {
                id = p.PublicId, userId = p.UserId,
                name = $"{p.FirstName} {p.LastName}".Trim(), avatarUrl = p.AvatarUrl, title = p.Title,
                subjects = mine.Select(s => s.Subject).Concat(engagements.Where(e => e.TutorProfileId == p.Id).Select(e => e.Subject))
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList(),
                sessionsDone = past.Count(s => s.Status == "completed"),
                hoursDone = Math.Round(hours, 1),
                lastSessionAt = past.FirstOrDefault()?.SessionDate,
                upcoming = upcoming.Take(5).Select(s => Row(s)).ToList(),
                recent = past.Take(10).Select(s => Row(s)).ToList(),
                engagements = engagements.Where(e => e.TutorProfileId == p.Id)
                    .Select(e => new { e.Subject, e.StartDate, e.EndDate, e.Weeks, e.Status, e.Mode }).ToList(),
                requests = requests.Where(r => r.TutorUserId == p.UserId).Take(10).Select(r => new
                {
                    r.Id, r.Message, r.Status, r.CreatedAt, r.AnsweredAt, r.DeclineReason,
                    report = r.ReportId is { } rid && reports.TryGetValue(rid, out var c) ? c : null,
                }).ToList(),
            };
        })
        .OrderByDescending(t => t.upcoming.Count > 0).ThenByDescending(t => t.lastSessionAt)
        .ToList();

        return Ok(new { tutors });
    }

    // ── Demande de rapport (parent) ─────────────────────────────────────────

    [HttpPost("api/parent/children/{childId:entityref}/follow/report-requests")]
    [Authorize(Policy = "ParentOnly")]
    public async Task<IActionResult> RequestReport([FromRoute] string childId, [FromBody] ParentReportRequestCreate req)
    {
        if (await LinkedChildAsync(childId) is not { } child) return Forbid();
        var parentId = User.GetUserId();

        if (await HttpContext.ResolveRefAsync(req.TutorId, db => db.TutorProfiles) is not { } profileId)
            return NotFound(new { error = "Tuteur introuvable." });
        var profileIds = await TutorProfileIdsForChildAsync(child);
        if (!profileIds.Contains(profileId))
            return StatusCode(403, new { error = "Ce tuteur ne suit pas votre enfant." });

        var tutorUserId = await _db.TutorProfiles.Where(p => p.Id == profileId).Select(p => p.UserId).FirstAsync();
        var message = string.IsNullOrWhiteSpace(req.Message) ? null : req.Message.Trim();
        if (message is { Length: > 1000 }) return BadRequest(new { error = "Message trop long (1000 caractères au plus)." });

        var alreadyPending = await _db.ParentReportRequests.AnyAsync(r =>
            r.ParentId == parentId && r.ChildId == child && r.TutorUserId == tutorUserId && r.Status == ParentReportRequestStatuses.Pending);
        if (alreadyPending)
            return Conflict(new { error = "Une demande de rapport est déjà en attente auprès de ce tuteur." });

        var request = new Models.Entities.ParentReportRequest { ParentId = parentId, ChildId = child, TutorUserId = tutorUserId, Message = message };
        _db.ParentReportRequests.Add(request);

        var names = await _db.Users.Where(u => u.Id == parentId || u.Id == child)
            .Select(u => new { u.Id, u.FirstName, u.LastName }).ToListAsync();
        var childName = names.FirstOrDefault(n => n.Id == child) is { } c ? $"{c.FirstName} {c.LastName}".Trim() : "";
        var parentName = names.FirstOrDefault(n => n.Id == parentId) is { } pa ? $"{pa.FirstName} {pa.LastName}".Trim() : "";
        await _db.SaveChangesAsync();

        _db.Notifications.Add(new Notification
        {
            UserId = tutorUserId,
            Title = "Demande de rapport",
            Message = $"{parentName} vous demande un rapport sur {childName}. Répondez depuis votre tableau de bord.",
            Type = "ParentReportRequest",
            RelatedEntityType = "ParentReportRequest",
            RelatedEntityId = request.Id,
            User = null!,
        });
        await _db.SaveChangesAsync();
        _logger.LogInformation("Demande de rapport {RequestId} : parent {ParentId} -> tuteur {TutorUserId} pour l'élève {ChildId}.",
            request.Id, parentId, tutorUserId, child);

        return Ok(new { request.Id, request.Status, request.CreatedAt });
    }

    // ── Demandes reçues (tuteur) ────────────────────────────────────────────

    [HttpGet("api/tutor/report-requests")]
    [Authorize(Roles = "teacher")]
    public async Task<IActionResult> MyRequests()
    {
        var me = User.GetUserId();
        var since = DateTime.UtcNow.AddDays(-60);
        var list = await _db.ParentReportRequests.AsNoTracking()
            .Where(r => r.TutorUserId == me && (r.Status == ParentReportRequestStatuses.Pending || r.CreatedAt >= since))
            .OrderBy(r => r.Status == ParentReportRequestStatuses.Pending ? 0 : 1).ThenByDescending(r => r.CreatedAt)
            .Take(50)
            .Select(r => new
            {
                r.Id, r.Message, r.Status, r.CreatedAt, r.AnsweredAt,
                parentName = (r.Parent!.FirstName + " " + r.Parent.LastName).Trim(),
                childName = (r.Child!.FirstName + " " + r.Child.LastName).Trim(),
                childId = r.Child.PublicId,
            })
            .ToListAsync();
        return Ok(list);
    }

    [HttpPost("api/tutor/report-requests/{id:int}/answer")]
    [Authorize(Roles = "teacher")]
    public async Task<IActionResult> Answer([FromRoute] int id, [FromBody] ParentReportRequestAnswer body)
    {
        var me = User.GetUserId();
        var request = await _db.ParentReportRequests.FirstOrDefaultAsync(r => r.Id == id && r.TutorUserId == me);
        if (request == null) return NotFound(new { error = "Demande introuvable." });
        if (request.Status != ParentReportRequestStatuses.Pending)
            return Conflict(new { error = "Cette demande a déjà reçu une réponse." });
        var content = body.Content?.Trim();
        if (string.IsNullOrWhiteSpace(content) || content.Length < 30)
            return BadRequest(new { error = "Le rapport doit faire au moins 30 caractères." });
        if (content.Length > 8000) return BadRequest(new { error = "Rapport trop long (8000 caractères au plus)." });

        var report = new ParentReport
        {
            ParentId = request.ParentId,
            ChildId = request.ChildId,
            ReportType = "ALaDemande",
            Content = content,
            EmitterType = "Tutor",
            EmitterId = me,
        };
        _db.ParentReports.Add(report);
        await _db.SaveChangesAsync();

        request.Status = ParentReportRequestStatuses.Answered;
        request.AnsweredAt = DateTime.UtcNow;
        request.ReportId = report.Id;
        var tutorName = FullName(await _db.Users.FindAsync(me));
        _db.Notifications.Add(new Notification
        {
            UserId = request.ParentId,
            Title = "Rapport du tuteur reçu",
            Message = $"{tutorName} a répondu à votre demande de rapport. Ouvrez Suivi de l'enfant pour le lire.",
            Type = "ParentReport",
            RelatedEntityType = "ParentReport",
            RelatedEntityId = report.Id,
            User = null!,
        });
        await _db.SaveChangesAsync();
        return Ok(new { request.Id, request.Status, reportId = report.Id });
    }

    [HttpPost("api/tutor/report-requests/{id:int}/decline")]
    [Authorize(Roles = "teacher")]
    public async Task<IActionResult> Decline([FromRoute] int id, [FromBody] ParentReportRequestDecline body)
    {
        var me = User.GetUserId();
        var request = await _db.ParentReportRequests.FirstOrDefaultAsync(r => r.Id == id && r.TutorUserId == me);
        if (request == null) return NotFound(new { error = "Demande introuvable." });
        if (request.Status != ParentReportRequestStatuses.Pending)
            return Conflict(new { error = "Cette demande a déjà reçu une réponse." });
        var reason = body.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
            return BadRequest(new { error = "Indiquez au parent pourquoi vous ne pouvez pas faire ce rapport." });
        if (reason.Length > 500) reason = reason[..500];

        request.Status = ParentReportRequestStatuses.Declined;
        request.AnsweredAt = DateTime.UtcNow;
        request.DeclineReason = reason;
        var tutorName = FullName(await _db.Users.FindAsync(me));
        _db.Notifications.Add(new Notification
        {
            UserId = request.ParentId,
            Title = "Demande de rapport déclinée",
            Message = $"{tutorName} ne peut pas faire ce rapport pour l'instant : {reason}",
            Type = "ParentReport",
            RelatedEntityType = "ParentReportRequest",
            RelatedEntityId = request.Id,
            User = null!,
        });
        await _db.SaveChangesAsync();
        return Ok(new { request.Id, request.Status });
    }
}
