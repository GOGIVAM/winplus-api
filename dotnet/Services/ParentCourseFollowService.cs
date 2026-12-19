using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Models.Entities;

namespace Backend.Services;

/// <summary>
/// Suivi de l'enfant par le parent, tâches quotidiennes (14/12/2026) :
///   * rapports réguliers : crée la demande de rapport au tuteur à chaque échéance choisie par le parent
///     (ParentReportSchedules), sauf si une demande est déjà en attente ;
///   * alertes de formation au parent (ParentAlerts + notification) : quiz d'une leçon raté au moins deux
///     fois sans jamais être réussi, formation sans activité depuis 7 jours. Une seule alerte par quiz et par
///     période d'inactivité, grâce à DedupKey ;
///   * objectifs liés à une formation : progression et clôture mises à jour (CourseGoalProgress).
/// </summary>
public sealed class ParentCourseFollowService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(7);
    internal const int InactiveDays = 7;
    /// <summary>Au-delà, la formation est considérée comme abandonnée de longue date : plus d'alerte.</summary>
    private const int InactiveMaxDays = 60;
    internal const string TypeQuiz = "QuizEchecs";
    internal const string TypeInactive = "FormationInactive";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ParentCourseFollowService> _logger;

    public ParentCourseFollowService(IServiceScopeFactory scopeFactory, ILogger<ParentCourseFollowService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(StartupDelay, stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            using (var scope = _scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var ntfy = scope.ServiceProvider.GetRequiredService<INtfyService>();
                try { await RunSchedulesAsync(db, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogError(ex, "Rapports réguliers : échec du passage."); }
                try { await RunCourseAlertsAsync(db, ntfy, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogError(ex, "Alertes de formation : échec du passage."); }
                try { await SyncGoalsAsync(db, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogError(ex, "Objectifs de formation : échec du passage."); }
            }

            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    // ── Rapports réguliers ──────────────────────────────────────────────────

    private static async Task RunSchedulesAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var due = await db.ParentReportSchedules.Where(s => s.NextRunAt <= now).ToListAsync(ct);
        foreach (var schedule in due) await RunScheduleAsync(db, schedule, now, ct);
    }

    /// <summary>Envoie la demande de rapport de l'échéance (si aucune n'est en attente) et fixe la suivante.</summary>
    internal static async Task RunScheduleAsync(ApplicationDbContext db, ParentReportSchedule schedule, DateTime now, CancellationToken ct)
    {
        schedule.NextRunAt = now.AddDays(schedule.FrequencyDays);
        schedule.LastRunAt = now;

        var stillFollows = await db.TutorBookings.AnyAsync(b => b.StudentUserId == schedule.ChildId && b.TutorProfile!.UserId == schedule.TutorUserId
                               && (b.Status == "confirmed" || b.Status == "completed"), ct)
                           || await db.TutorEngagements.AnyAsync(e => e.StudentUserId == schedule.ChildId && e.TutorProfile!.UserId == schedule.TutorUserId
                               && (e.Status == TutorEngagementStatuses.Active || e.Status == TutorEngagementStatuses.PendingTutorApproval), ct)
                           || await db.TutorAssignmentBeneficiaries.AnyAsync(b => b.StudentUserId == schedule.ChildId
                               && b.TutorAssignment!.TutorProfile!.UserId == schedule.TutorUserId && b.TutorAssignment.Status == TutorAssignmentStatuses.Active, ct);
        var pending = await db.ParentReportRequests.AnyAsync(r => r.ParentId == schedule.ParentId && r.ChildId == schedule.ChildId
                          && r.TutorUserId == schedule.TutorUserId && r.Status == ParentReportRequestStatuses.Pending, ct);
        if (!stillFollows || pending) { await db.SaveChangesAsync(ct); return; }

        var every = schedule.FrequencyDays == 30 ? "chaque mois" : "toutes les deux semaines";
        var request = new ParentReportRequest
        {
            ParentId = schedule.ParentId, ChildId = schedule.ChildId, TutorUserId = schedule.TutorUserId,
            Message = $"Rapport régulier ({every}) : progrès, difficultés et prochaines étapes.",
        };
        db.ParentReportRequests.Add(request);
        await db.SaveChangesAsync(ct);

        var names = await db.Users.Where(u => u.Id == schedule.ParentId || u.Id == schedule.ChildId)
            .Select(u => new { u.Id, Name = (u.FirstName + " " + u.LastName).Trim() }).ToListAsync(ct);
        var parentName = names.FirstOrDefault(n => n.Id == schedule.ParentId)?.Name ?? "";
        var childName = names.FirstOrDefault(n => n.Id == schedule.ChildId)?.Name ?? "";
        db.Notifications.Add(new Notification
        {
            UserId = schedule.TutorUserId,
            Title = "Rapport régulier à envoyer",
            Message = $"{parentName} attend votre rapport régulier ({every}) sur {childName}. Répondez depuis votre tableau de bord.",
            Type = "ParentReportRequest",
            RelatedEntityType = "ParentReportRequest",
            RelatedEntityId = request.Id,
            User = null!,
        });
        await db.SaveChangesAsync(ct);
    }

    // ── Alertes de formation ────────────────────────────────────────────────

    private sealed record PendingAlert(int ParentId, int ChildId, string Type, string DedupKey, string Content, LocalizedText Title, LocalizedText Message);

    private async Task RunCourseAlertsAsync(ApplicationDbContext db, INtfyService ntfy, CancellationToken ct)
    {
        var links = await db.ParentStudentLinks.AsNoTracking().Where(l => l.Status == "accepted")
            .Select(l => new { l.ParentId, l.StudentId }).Distinct().ToListAsync(ct);
        if (links.Count == 0) return;
        var childIds = links.Select(l => l.StudentId).Distinct().ToList();

        var enrollments = await db.CourseEnrollments.AsNoTracking()
            .Where(e => childIds.Contains(e.UserId) && e.IsActive && e.CompletedAt == null)
            .Select(e => new { e.UserId, e.CourseId, e.EnrolledAt, e.LastAccessedAt, e.Course.Title })
            .ToListAsync(ct);
        if (enrollments.Count == 0) return;
        var courseIds = enrollments.Select(e => e.CourseId).Distinct().ToList();
        var enrolledChildren = enrollments.Select(e => e.UserId).Distinct().ToList();

        var lastProgress = await db.LessonProgress.AsNoTracking()
            .Where(p => enrolledChildren.Contains(p.UserId) && courseIds.Contains(p.CourseId))
            .GroupBy(p => new { p.UserId, p.CourseId })
            .Select(g => new { g.Key.UserId, g.Key.CourseId, Last = g.Max(p => p.UpdatedAt) })
            .ToListAsync(ct);
        var lastByKey = lastProgress.ToDictionary(x => (x.UserId, x.CourseId), x => x.Last);

        var quizLessons = await db.CourseLessons.AsNoTracking()
            .Where(l => courseIds.Contains(l.CourseId) && l.IsPublished && l.QuizId != null)
            .Select(l => new { l.CourseId, QuizId = l.QuizId!.Value, l.Title })
            .ToListAsync(ct);
        var quizIds = quizLessons.Select(q => q.QuizId).Distinct().ToList();
        var attempts = await db.QuizAttempts.AsNoTracking()
            .Where(a => enrolledChildren.Contains(a.UserId) && quizIds.Contains(a.QuizId))
            .GroupBy(a => new { a.UserId, a.QuizId })
            .Select(g => new { g.Key.UserId, g.Key.QuizId, Fails = g.Count(a => !a.Passed), Passed = g.Any(a => a.Passed), Last = g.Max(a => a.CompletedAt) })
            .ToListAsync(ct);

        var childNames = await db.Users.AsNoTracking().Where(u => enrolledChildren.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FirstName ?? "", ct);

        var now = DateTime.UtcNow;
        var found = new List<PendingAlert>();
        foreach (var e in enrollments)
        {
            var name = childNames.TryGetValue(e.UserId, out var n) && !string.IsNullOrWhiteSpace(n) ? n : "Votre enfant";
            var parents = links.Where(l => l.StudentId == e.UserId).Select(l => l.ParentId).ToList();

            var last = new[] { lastByKey.TryGetValue((e.UserId, e.CourseId), out var lp) ? lp : (DateTime?)null, e.LastAccessedAt, e.EnrolledAt }
                .Where(d => d != null).Max()!.Value;
            var idle = (int)(now - last).TotalDays;
            if (idle >= InactiveDays && idle <= InactiveMaxDays)
            {
                foreach (var p in parents)
                    found.Add(new PendingAlert(p, e.UserId, TypeInactive, $"course-inactive:{e.CourseId}:{last:yyyyMMdd}",
                        $"{name} n'a pas ouvert la formation « {e.Title} » depuis {idle} jours. Un petit mot d'encouragement peut l'aider à reprendre.",
                        new("Formation en pause", "Course on hold"),
                        new($"{name} n'a pas ouvert « {e.Title} » depuis {idle} jours.", $"{name} has not opened \"{e.Title}\" for {idle} days.")));
            }

            foreach (var q in quizLessons.Where(q => q.CourseId == e.CourseId))
            {
                var a = attempts.FirstOrDefault(x => x.UserId == e.UserId && x.QuizId == q.QuizId);
                if (a == null || a.Passed || a.Fails < 2) continue;
                foreach (var p in parents)
                    found.Add(new PendingAlert(p, e.UserId, TypeQuiz, $"quiz-fail:{q.QuizId}",
                        $"{name} a raté {a.Fails} fois le quiz de la leçon « {q.Title} » (formation « {e.Title} »). Revoir la leçon ensemble ou demander l'aide d'un tuteur peut débloquer la situation.",
                        new("Quiz difficile", "Struggling with a quiz"),
                        new($"{name} a raté {a.Fails} fois le quiz « {q.Title} ».", $"{name} failed the \"{q.Title}\" quiz {a.Fails} times.")));
            }
        }
        if (found.Count == 0) return;

        var parentIds = found.Select(f => f.ParentId).Distinct().ToList();
        var existing = (await db.ParentAlerts.AsNoTracking()
                .Where(a => parentIds.Contains(a.ParentId) && (a.Type == TypeQuiz || a.Type == TypeInactive) && a.DedupKey != null)
                .Select(a => new { a.ParentId, a.ChildId, a.DedupKey }).ToListAsync(ct))
            .Select(a => (a.ParentId, a.ChildId, a.DedupKey!)).ToHashSet();

        var created = 0;
        foreach (var f in found)
        {
            if (!existing.Add((f.ParentId, f.ChildId, f.DedupKey))) continue;
            db.ParentAlerts.Add(new ParentAlert
            {
                ParentId = f.ParentId, ChildId = f.ChildId, Type = f.Type, Severity = "Medium",
                Content = f.Content, DedupKey = f.DedupKey, DetectedAt = now,
            });
            // Enregistrée avant la notification : jamais renvoyée si le passage s'interrompt.
            await db.SaveChangesAsync(ct);
            created++;
            await ntfy.PublishLocalizedAsync(db, $"winplus-user-{f.ParentId}", f.Title, f.Message,
                userId: f.ParentId, type: "ParentFollow", relatedEntityType: "Child", relatedEntityId: f.ChildId);
        }
        if (created > 0) _logger.LogInformation("Alertes de formation : {Count} nouvelle(s).", created);
    }

    // ── Objectifs de formation ──────────────────────────────────────────────

    private static async Task SyncGoalsAsync(ApplicationDbContext db, CancellationToken ct)
    {
        var goals = await db.Goals.Where(g => g.CourseId != null && (g.Status == GoalStatus.Active || g.Status == GoalStatus.Accepted))
            .ToListAsync(ct);
        if (goals.Count > 0) await CourseGoalProgress.SyncAsync(db, goals, ct);
    }
}
