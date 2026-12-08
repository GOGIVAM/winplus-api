using Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Notifications des invitations de réseau (08/12/2026) : invitation professeur-élève envoyée et acceptée,
/// demande de liaison parent acceptée par l'élève. Avant, seule la demande du parent prévenait l'élève ;
/// les autres invitations n'arrivaient que si l'on ouvrait « Mon réseau ». Un échec d'envoi ne bloque
/// jamais l'action : il est seulement journalisé.
/// </summary>
public static class LinkNotifications
{
    public static async Task NotifyAsync(HttpContext http, ApplicationDbContext db, ILogger logger,
        int fromUserId, int toUserId, Func<string, LocalizedText> title, Func<string, LocalizedText> message,
        string type, string relatedEntityType, int? relatedEntityId)
    {
        try
        {
            if (http.RequestServices.GetService(typeof(INtfyService)) is not INtfyService ntfy) return;
            var from = await db.Users.AsNoTracking().Where(u => u.Id == fromUserId)
                .Select(u => new { u.FirstName, u.LastName }).FirstOrDefaultAsync();
            var name = $"{from?.FirstName} {from?.LastName}".Trim();
            await ntfy.PublishLocalizedAsync(db, $"winplus-user-{toUserId}", title(name), message(name),
                priority: "high", userId: toUserId, type: type,
                relatedEntityType: relatedEntityType, relatedEntityId: relatedEntityId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Notification {Type} non envoyée à {User}", type, toUserId);
        }
    }
}
