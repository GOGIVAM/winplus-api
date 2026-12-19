using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Models.Entities;

namespace Backend.Services;

/// <summary>
/// Objectifs liés à une formation (14/12/2026) : la progression se calcule sur les leçons publiées
/// de la formation, ou du seul chapitre visé, que l'élève a terminées. Un objectif actif qui atteint
/// 100 % passe en Completed. Appelé à la lecture du suivi parent et chaque jour par ParentCourseFollowService.
/// </summary>
public static class CourseGoalProgress
{
    public sealed record Result(int GoalId, int LessonsDone, int LessonsTotal, int Percent);

    /// <summary>Met à jour Progress (et Completed) des objectifs de formation suivis par le contexte.</summary>
    public static async Task<Dictionary<int, Result>> SyncAsync(ApplicationDbContext db, List<Goal> goals, CancellationToken ct = default)
    {
        var results = new Dictionary<int, Result>();
        var linked = goals.Where(g => g.CourseId != null).ToList();
        if (linked.Count == 0) return results;

        var courseIds = linked.Select(g => g.CourseId!.Value).Distinct().ToList();
        var userIds = linked.Select(g => g.UserId).Distinct().ToList();
        var lessons = await db.CourseLessons.AsNoTracking()
            .Where(l => courseIds.Contains(l.CourseId) && l.IsPublished)
            .Select(l => new { l.Id, l.CourseId, SectionId = l.Section.Id })
            .ToListAsync(ct);
        var done = await db.LessonProgress.AsNoTracking()
            .Where(p => userIds.Contains(p.UserId) && courseIds.Contains(p.CourseId) && p.IsCompleted)
            .Select(p => new { p.UserId, p.LessonId })
            .ToListAsync(ct);
        var doneSet = done.Select(d => (d.UserId, d.LessonId)).ToHashSet();

        var changed = false;
        foreach (var g in linked)
        {
            var scope = lessons.Where(l => l.CourseId == g.CourseId && (g.CourseSectionId == null || l.SectionId == g.CourseSectionId)).ToList();
            var total = scope.Count;
            var ok = scope.Count(l => doneSet.Contains((g.UserId, l.Id)));
            var pct = total == 0 ? 0 : (int)Math.Round(ok * 100.0 / total);
            results[g.Id] = new Result(g.Id, ok, total, pct);

            if (g.Status is GoalStatus.Active or GoalStatus.Accepted && g.Progress != pct)
            {
                g.Progress = pct;
                g.UpdatedAt = DateTime.UtcNow;
                if (pct >= 100 && total > 0)
                {
                    g.Status = GoalStatus.Completed;
                    g.CompletedAt = DateTime.UtcNow;
                }
                changed = true;
            }
        }
        if (changed) await db.SaveChangesAsync(ct);
        return results;
    }
}
