using System.Security.Cryptography;
using System.Text;
using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <param name="PageUrl">Page du site, qui demande confirmation.</param>
/// <param name="OneClickUrl">Adresse de l'API pour le bouton de la messagerie (RFC 8058).</param>
public sealed record UnsubscribeLinks(string PageUrl, string OneClickUrl);

public interface IEmailUnsubscribeService
{
    /// <summary>Liens propres à ce destinataire, ou null si l'adresse n'a pas de compte.</summary>
    Task<UnsubscribeLinks?> CreateAsync(string email, NotificationCategory category, CancellationToken ct = default);

    /// <summary>Applique un jeton signé. Renvoie la catégorie coupée, ou null si le jeton est invalide.</summary>
    Task<NotificationCategory?> ApplyAsync(string? token, CancellationToken ct = default);
}

/// <summary>
/// Désabonnement sans connexion. Le jeton (compte, catégorie, signature) ne
/// contient pas l'adresse et ne permet que de couper cette catégorie. Il n'expire
/// pas : le lien d'un vieil e-mail doit encore marcher.
/// </summary>
public sealed class EmailUnsubscribeService : IEmailUnsubscribeService
{
    /// <summary>Emplacement du lien dans un message. Sans lui, le lien est ajouté à la fin.</summary>
    public const string Placeholder = "<!--desabonnement-->";

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<EmailUnsubscribeService> _logger;
    private readonly byte[] _key;
    private readonly string _site;
    private readonly string _api;

    public EmailUnsubscribeService(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<EmailUnsubscribeService> logger)
    {
        _scopes = scopes;
        _logger = logger;
        var secret = configuration["JWT:SecretKey"] ?? throw new InvalidOperationException("JWT:SecretKey non configuré");
        // Clé dérivée : une signature d'ici ne vaut rien ailleurs, et inversement.
        _key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes("winplus-desabonnement-v1"));
        _site = (configuration["App:FrontendUrl"] ?? "https://winplus.cm").TrimEnd('/');
        _api = (configuration["App:ApiUrl"]
            ?? (DeploymentEnvironment.IsIntegration(configuration) ? "https://api.integration.winplus.cm" : "https://api.winplus.cm")).TrimEnd('/');
    }

    public async Task<UnsubscribeLinks?> CreateAsync(string email, NotificationCategory category, CancellationToken ct = default)
    {
        if (category == NotificationCategory.Transactional) return null;
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var key = email.Trim().ToLower();
            var id = await db.Users.AsNoTracking().Where(u => u.Email.ToLower() == key).Select(u => (Guid?)u.PublicId).FirstOrDefaultAsync(ct);
            if (id == null) return null;
            var token = Token(id.Value, category);
            return new($"{_site}/unsubscribe?t={token}", $"{_api}/api/email-preferences/unsubscribe?t={token}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Lien de désabonnement impossible à créer");
            return null;
        }
    }

    private string Token(Guid id, NotificationCategory category)
    {
        var content = $"{id:N}.{category}";
        return $"{content}.{Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(content))).ToLowerInvariant()}";
    }

    public async Task<NotificationCategory?> ApplyAsync(string? token, CancellationToken ct = default)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 3 } || !Guid.TryParseExact(parts[0], "N", out var id)
            || !Enum.TryParse<NotificationCategory>(parts[1], out var category) || category == NotificationCategory.Transactional
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Token(id, category)), Encoding.UTF8.GetBytes(token!)))
            return null;

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var userId = await db.Users.Where(u => u.PublicId == id).Select(u => (int?)u.Id).FirstOrDefaultAsync(ct);
        if (userId == null) return null;

        var settings = await db.UserNotificationSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (settings == null) db.UserNotificationSettings.Add(settings = new UserNotificationSettings { UserId = userId.Value });
        switch (category)
        {
            case NotificationCategory.Newsletters: settings.Newsletters = false; break;
            case NotificationCategory.Promotions: settings.Promotions = false; break;
            // Rapports et rappels : ces catégories commandent aussi les notifications
            // de l'application. On coupe donc le canal e-mail, rien d'autre.
            default: settings.EmailNotifications = false; break;
        }
        settings.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return category;
    }

    /// <summary>Place le lien à l'emplacement prévu, sinon à la fin du message. Sans lien, retire l'emplacement.</summary>
    public static string AddFooterLink(string html, UnsubscribeLinks? links)
    {
        var link = links == null ? "" : $@"<br><a href=""{links.PageUrl}"" style=""color:#888"">Se désabonner · Unsubscribe</a>";
        if (html.Contains(Placeholder)) return html.Replace(Placeholder, link);
        if (links == null) return html;
        var block = $@"<p style=""font-family:sans-serif;font-size:12px;color:#888;text-align:center"">{link["<br>".Length..]}</p>";
        var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? html + block : html.Insert(end, block);
    }
}
