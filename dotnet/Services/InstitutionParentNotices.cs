using Backend.Data;
using Backend.Utils;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Information des parents sur la vie de l'établissement (03/12/2026, étape 1.5 du chantier des trois modes) :
/// avant, un parent n'apprenait un devoir que lorsqu'il était en retard (alerte quotidienne) et ne voyait ni les
/// devoirs ni les examens blancs de son enfant (les routes « mine » ne servaient que l'élève connecté).
/// </summary>
public static class InstitutionParentNotices
{
    /// <summary>
    /// Élève dont on lit les devoirs ou examens : l'élève connecté lui-même, ou, pour un parent, l'enfant désigné
    /// par <paramref name="childRef"/> (entier ou identifiant public) s'il lui est relié (lien accepté). Null sinon.
    /// </summary>
    public static async Task<int?> SubjectAsync(ApplicationDbContext db, Microsoft.AspNetCore.Http.HttpContext http,
        int userId, string? role, string? childRef)
    {
        if (role != "parent") return userId;
        if (string.IsNullOrWhiteSpace(childRef) || await http.ResolveUserRefAsync(childRef) is not { } childId) return null;
        var linked = await db.ParentStudentLinks.AsNoTracking()
            .AnyAsync(l => l.ParentId == userId && l.StudentId == childId && l.Status == "accepted");
        return linked ? childId : null;
    }

    /// <summary>
    /// Prévient les parents reliés (liens acceptés) des élèves <paramref name="studentIds"/>, une notification par
    /// parent et par enfant, dans la langue du parent. Le texte reçoit le prénom de l'enfant (vide s'il manque : voir
    /// <see cref="Child"/>).
    /// </summary>
    public static void NotifyParents(IServiceScopeFactory scopes, ILogger logger, IReadOnlyList<int> studentIds,
        Func<string, (LocalizedText Title, LocalizedText Message)> build, string type, string relatedType, int relatedId)
    {
        if (studentIds.Count == 0) return;
        var ids = studentIds.Distinct().ToList();
        _ = Task.Run(async () =>
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ntfy = scope.ServiceProvider.GetRequiredService<INtfyService>();
            var pairs = await db.ParentStudentLinks.AsNoTracking()
                .Where(l => l.Status == "accepted" && ids.Contains(l.StudentId))
                .Select(l => new { l.ParentId, Child = l.Student!.FirstName ?? "" })
                .ToListAsync();
            foreach (var p in pairs)
            {
                try
                {
                    var (title, message) = build(p.Child.Trim());
                    await ntfy.PublishLocalizedAsync(db, $"winplus-user-{p.ParentId}", title, message, userId: p.ParentId,
                        type: type, relatedEntityType: relatedType, relatedEntityId: relatedId);
                }
                catch (Exception ex) { logger.LogWarning(ex, "{Type} {Id} non notifié au parent {ParentId}", type, relatedId, p.ParentId); }
            }
        });
    }

    /// <summary>Prénom de l'enfant, ou « votre enfant » / « your child » s'il manque.</summary>
    public static LocalizedText Child(string name) =>
        string.IsNullOrWhiteSpace(name) ? new("votre enfant", "your child") : new(name, name);
}
