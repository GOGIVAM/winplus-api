using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Utils;

namespace Backend.Controllers;

public record ParentReportRequestCreate(string TutorId, string? Message);
public record ParentReportRequestAnswer(string? Content);
public record ParentReportRequestDecline(string? Reason);
public record ParentReportScheduleUpdate(string TutorId, int FrequencyDays);
public record ParentCourseGoalCreate(int CourseId, int? SectionId, DateTime Deadline, string? Title);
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
    private readonly INtfyService _ntfy;
    private readonly ILogger<ParentFollowController> _logger;

    public ParentFollowController(ApplicationDbContext db, INtfyService ntfy, ILogger<ParentFollowController> logger)
    {
        _db = db;
        _ntfy = ntfy;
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

        // Objectifs liés aux formations : progression recalculée (et objectif atteint clôturé) à la lecture.
        var goals = await _db.Goals
            .Where(g => g.UserId == child && g.CourseId != null && courseIds.Contains(g.CourseId.Value) && g.Status != GoalStatus.Cancelled)
            .OrderByDescending(g => g.CreatedAt)
            .ToListAsync();
        var goalProgress = await CourseGoalProgress.SyncAsync(_db, goals);
        var sectionTitles = lessons.GroupBy(l => l.SectionId).ToDictionary(g => g.Key, g => g.First().SectionTitle);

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
                // Quiz ratés au moins deux fois et jamais réussis : l'enfant bloque sur ces leçons.
                struggling = quizRows.Where(l => !l.quiz!.passed && l.quiz.attempts >= 2)
                    .Select(l => new { lessonId = l.Id, l.Title, l.quiz!.attempts, l.quiz.bestScore }).ToList(),
                goals = goals.Where(g => g.CourseId == e.CourseId).Select(g =>
                {
                    goalProgress.TryGetValue(g.Id, out var gp);
                    return new
                    {
                        g.Id, g.Title, g.Status, targetDate = g.TargetDate, g.CompletedAt,
                        sectionId = g.CourseSectionId,
                        sectionTitle = g.CourseSectionId is { } sid && sectionTitles.TryGetValue(sid, out var st) ? st : null,
                        progressPercent = gp?.Percent ?? 0, lessonsDone = gp?.LessonsDone ?? 0, lessonsTotal = gp?.LessonsTotal ?? 0,
                        proposedByParent = g.ProposedByUserId != null,
                    };
                }).ToList(),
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
            .Select(p => new { p.Id, p.PublicId, p.UserId, UserRef = p.User!.PublicId, p.Title, p.User.FirstName, p.User.LastName, p.User.AvatarUrl })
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
        var schedules = await _db.ParentReportSchedules.AsNoTracking()
            .Where(s => s.ParentId == parentId && s.ChildId == child && tutorUserIds.Contains(s.TutorUserId))
            .ToDictionaryAsync(s => s.TutorUserId, s => new { frequencyDays = s.FrequencyDays, nextRunAt = s.NextRunAt });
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
                id = p.PublicId, userId = p.UserRef,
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
                schedule = schedules.TryGetValue(p.UserId, out var sch) ? sch : null,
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

    // ── Rapport régulier (parent) ───────────────────────────────────────────

    /// <summary>Le parent choisit un rapport toutes les 2 semaines (14) ou chaque mois (30) ; 0 arrête.
    /// La première demande part tout de suite si aucune n'est en attente.</summary>
    [HttpPut("api/parent/children/{childId:entityref}/follow/report-schedule")]
    [Authorize(Policy = "ParentOnly")]
    public async Task<IActionResult> SetReportSchedule([FromRoute] string childId, [FromBody] ParentReportScheduleUpdate req)
    {
        if (await LinkedChildAsync(childId) is not { } child) return Forbid();
        var parentId = User.GetUserId();
        if (req.FrequencyDays != 0 && !ParentReportScheduleFrequencies.Allowed.Contains(req.FrequencyDays))
            return BadRequest(new { error = "Fréquence non prise en charge (toutes les 2 semaines ou chaque mois)." });

        if (await HttpContext.ResolveRefAsync(req.TutorId, db => db.TutorProfiles) is not { } profileId)
            return NotFound(new { error = "Tuteur introuvable." });
        if (!(await TutorProfileIdsForChildAsync(child)).Contains(profileId))
            return StatusCode(403, new { error = "Ce tuteur ne suit pas votre enfant." });
        var tutorUserId = await _db.TutorProfiles.Where(p => p.Id == profileId).Select(p => p.UserId).FirstAsync();

        var schedule = await _db.ParentReportSchedules.FirstOrDefaultAsync(s =>
            s.ParentId == parentId && s.ChildId == child && s.TutorUserId == tutorUserId);
        if (req.FrequencyDays == 0)
        {
            if (schedule != null) { _db.ParentReportSchedules.Remove(schedule); await _db.SaveChangesAsync(); }
            return Ok(new { schedule = (object?)null });
        }

        var now = DateTime.UtcNow;
        if (schedule == null)
        {
            schedule = new ParentReportSchedule { ParentId = parentId, ChildId = child, TutorUserId = tutorUserId, FrequencyDays = req.FrequencyDays, NextRunAt = now };
            _db.ParentReportSchedules.Add(schedule);
        }
        else
        {
            // Changer de fréquence recale la prochaine échéance sur la dernière demande envoyée.
            schedule.NextRunAt = (schedule.LastRunAt ?? now).AddDays(req.FrequencyDays);
            schedule.FrequencyDays = req.FrequencyDays;
        }
        await _db.SaveChangesAsync();
        if (schedule.NextRunAt <= now)
            await ParentCourseFollowService.RunScheduleAsync(_db, schedule, now, HttpContext.RequestAborted);

        return Ok(new { schedule = new { frequencyDays = schedule.FrequencyDays, nextRunAt = schedule.NextRunAt } });
    }

    // ── Objectif lié à une formation (parent) ───────────────────────────────

    /// <summary>Le parent propose un objectif sur une formation (ou un de ses chapitres) avec une échéance.
    /// Même circuit que les autres objectifs proposés : l'enfant accepte, modifie ou refuse.</summary>
    [HttpPost("api/parent/children/{childId:entityref}/follow/course-goals")]
    [Authorize(Policy = "ParentOnly")]
    public async Task<IActionResult> ProposeCourseGoal([FromRoute] string childId, [FromBody] ParentCourseGoalCreate req)
    {
        if (await LinkedChildAsync(childId) is not { } child) return Forbid();
        var parentId = User.GetUserId();

        var course = await _db.CourseEnrollments.AsNoTracking()
            .Where(e => e.UserId == child && e.IsActive && e.CourseId == req.CourseId)
            .Select(e => new { e.CourseId, e.Course.Title }).FirstOrDefaultAsync();
        if (course == null) return NotFound(new { error = "Votre enfant ne suit pas cette formation." });
        string? sectionTitle = null;
        if (req.SectionId is { } sid)
        {
            sectionTitle = await _db.CourseSections.AsNoTracking().Where(s => s.Id == sid && s.CourseId == req.CourseId)
                .Select(s => s.Title).FirstOrDefaultAsync();
            if (sectionTitle == null) return NotFound(new { error = "Chapitre introuvable dans cette formation." });
        }
        if (req.Deadline.Date < DateTime.UtcNow.Date)
            return BadRequest(new { error = "L'échéance doit être aujourd'hui ou plus tard." });

        var title = string.IsNullOrWhiteSpace(req.Title)
            ? (sectionTitle != null ? $"Finir le chapitre « {sectionTitle} »" : $"Finir la formation « {course.Title} »")
            : req.Title.Trim();
        if (title.Length > 200) title = title[..200];

        var goal = new Goal
        {
            UserId = child,
            Title = title,
            Description = sectionTitle != null ? $"{course.Title} · {sectionTitle}" : course.Title,
            Type = "course",
            TargetDate = DateTime.SpecifyKind(req.Deadline.Date, DateTimeKind.Utc),
            Status = GoalStatus.Pending,
            ProposedByUserId = parentId,
            CourseId = req.CourseId,
            CourseSectionId = req.SectionId,
        };
        _db.Goals.Add(goal);
        await _db.SaveChangesAsync();

        var parentName = FullName(await _db.Users.FindAsync(parentId));
        await _ntfy.PublishLocalizedAsync(_db,
            topic: $"winplus-user-{child}",
            title: new("Nouvel objectif proposé", "New goal suggested"),
            message: new($"{parentName} vous propose un objectif : « {goal.Title} » avant le {goal.TargetDate:dd/MM}. Acceptez, modifiez ou refusez-le.",
                         $"{parentName} suggests a goal: \"{goal.Title}\" by {goal.TargetDate:MM/dd}. Accept, edit or decline it."),
            userId: child, type: "goal", relatedEntityType: "Goal", relatedEntityId: goal.Id);

        return Ok(new { goal.Id, goal.Title, goal.Status, targetDate = goal.TargetDate });
    }

    // ── Temps d'étude par jour (parent) ─────────────────────────────────────

    /// <summary>
    /// Minutes d'étude par jour sur les derniers jours (7 par défaut, 30 au plus), par activité :
    /// leçons de formation (temps regardé, compté le jour de la dernière reprise de la leçon), quiz,
    /// révisions et séances de tutorat terminées. Les jours sont en heure UTC.
    /// </summary>
    [HttpGet("api/parent/children/{childId:entityref}/follow/study-time")]
    [Authorize(Policy = "ParentOnly")]
    public async Task<IActionResult> GetStudyTime([FromRoute] string childId, [FromQuery] int days = 7)
    {
        if (await LinkedChildAsync(childId) is not { } child) return Forbid();
        days = Math.Clamp(days, 1, 30);
        var today = DateTime.UtcNow.Date;
        var from = today.AddDays(-(days - 1));

        var lessons = await _db.LessonProgress.AsNoTracking()
            .Where(p => p.UserId == child && p.UpdatedAt >= from && p.WatchTimeSec > 0)
            .Select(p => new { Day = p.UpdatedAt.Date, p.WatchTimeSec }).ToListAsync();
        var quizzes = await _db.QuizAttempts.AsNoTracking()
            .Where(a => a.UserId == child && a.CompletedAt >= from)
            .Select(a => new { a.CompletedAt, a.TimeSpentSeconds }).ToListAsync();
        var revisions = await _db.StudySessions.AsNoTracking()
            .Where(s => s.UserId == child && (s.CompletedAt ?? s.CreatedAt) >= from)
            .Select(s => new { Day = (s.CompletedAt ?? s.CreatedAt).Date, s.Duration }).ToListAsync();
        var fromDate = DateOnly.FromDateTime(from);
        var sessions = await _db.TutorBookings.AsNoTracking()
            .Where(b => b.StudentUserId == child && b.Status == "completed" && b.SessionDate >= fromDate)
            .Select(b => new { b.SessionDate, b.StartTime, b.EndTime }).ToListAsync();

        var rows = Enumerable.Range(0, days).Select(i =>
        {
            var d = from.AddDays(i);
            var dd = DateOnly.FromDateTime(d);
            var courses = (int)Math.Round(lessons.Where(l => l.Day == d).Sum(l => l.WatchTimeSec) / 60.0);
            var quiz = (int)Math.Round(quizzes.Where(q => q.CompletedAt.Date == d).Sum(q => q.TimeSpentSeconds ?? 0) / 60.0);
            var rev = revisions.Where(r => r.Day == d).Sum(r => r.Duration);
            var tut = (int)Math.Round(sessions.Where(s => s.SessionDate == dd).Sum(s => (s.EndTime - s.StartTime).TotalMinutes));
            return new { date = dd, courses, quizzes = quiz, revisions = rev, tutoring = tut, total = courses + quiz + rev + tut };
        }).ToList();

        return Ok(new { days = rows, totalMinutes = rows.Sum(r => r.total), activeDays = rows.Count(r => r.total > 0) });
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
