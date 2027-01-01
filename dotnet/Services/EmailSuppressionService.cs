using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>Adresses auxquelles WinPlus n'écrit plus (erreur définitive ou plainte signalée par un fournisseur).</summary>
public interface IEmailSuppressionService
{
    Task<bool> IsSuppressedAsync(string email, CancellationToken ct = default);

    /// <summary>Bloque des adresses. Rejouable : un avis reçu deux fois ne change rien ; une plainte prime sur une erreur.</summary>
    Task SuppressAsync(IEnumerable<string> emails, string reason, string provider, CancellationToken ct = default);
}

public sealed class EmailSuppressionService : IEmailSuppressionService
{
    public const string Bounce = "bounce";
    public const string Complaint = "complaint";

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<EmailSuppressionService> _logger;

    public EmailSuppressionService(IServiceScopeFactory scopes, ILogger<EmailSuppressionService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public static string Normalize(string email) => email.Trim().ToLowerInvariant();

    public async Task<bool> IsSuppressedAsync(string email, CancellationToken ct = default)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var key = Normalize(email);
            return await db.EmailSuppressions.AsNoTracking().AnyAsync(s => s.Email == key, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Liste illisible : on envoie. Un code de connexion perdu est pire qu'un rebond de plus.
            _logger.LogWarning(ex, "Liste des adresses bloquées illisible : envoi maintenu");
            return false;
        }
    }

    public async Task SuppressAsync(IEnumerable<string> emails, string reason, string provider, CancellationToken ct = default)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var email in emails.Where(e => !string.IsNullOrWhiteSpace(e)).Select(Normalize).Where(e => e.Length <= 256).Distinct())
        {
            var existing = await db.EmailSuppressions.FirstOrDefaultAsync(s => s.Email == email, ct);
            if (existing == null)
                db.EmailSuppressions.Add(new EmailSuppression { Email = email, Reason = reason, Provider = provider });
            else if (reason == Complaint)
                existing.Reason = Complaint;
            _logger.LogWarning("Adresse bloquée : {Recipient} ({Reason}, {Provider})", EmailDelivery.MaskAddress(email), reason, provider);
        }
        await db.SaveChangesAsync(ct);
    }
}
