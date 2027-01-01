using System.Text;
using System.Text.Json;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Controllers;

/// <summary>
/// Désabonnement et avis des fournisseurs d'e-mails. Routes sans connexion :
/// chacune exige une signature.
///
/// POST /api/email-preferences/unsubscribe?t=  page du site ou bouton de la messagerie
/// POST /api/webhooks/email/resend             Resend:WebhookSecret
/// POST /api/webhooks/email/ses                Ses:TopicArn
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api")]
public class EmailEventsController : ControllerBase
{
    private const int MaxBody = 256 * 1024;

    private readonly IEmailSuppressionService _suppressions;
    private readonly IEmailUnsubscribeService _unsubscribe;
    private readonly IConfiguration _configuration;
    private readonly ILogger<EmailEventsController> _logger;

    public EmailEventsController(IEmailSuppressionService suppressions, IEmailUnsubscribeService unsubscribe,
        IConfiguration configuration, ILogger<EmailEventsController> logger)
    {
        _suppressions = suppressions;
        _unsubscribe = unsubscribe;
        _configuration = configuration;
        _logger = logger;
    }

    /// <summary>POST seulement : un antivirus qui visite les liens d'un e-mail ne doit désabonner personne.</summary>
    [HttpPost("email-preferences/unsubscribe")]
    public async Task<IActionResult> Unsubscribe([FromQuery(Name = "t")] string? token, CancellationToken ct)
    {
        var category = await _unsubscribe.ApplyAsync(token, ct);
        return category == null
            ? BadRequest(new { success = false, code = "invalid_link", error = "Lien de désabonnement invalide." })
            : Ok(new { success = true, data = new { category = category.ToString()!.ToLowerInvariant() } });
    }

    [HttpPost("webhooks/email/resend")]
    [RequestSizeLimit(MaxBody)]
    public async Task<IActionResult> Resend(CancellationToken ct)
    {
        var body = await BodyAsync(ct);
        if (!ResendWebhook.IsValid(_configuration["Resend:WebhookSecret"], Request.Headers["svix-id"], Request.Headers["svix-timestamp"],
                Request.Headers["svix-signature"], body, DateTimeOffset.UtcNow))
            return Unauthorized();
        return await ApplyAsync(() => ResendWebhook.Read(body), "resend", ct);
    }

    [HttpPost("webhooks/email/ses")]
    [RequestSizeLimit(MaxBody)]
    public async Task<IActionResult> Ses([FromServices] SnsMessageVerifier sns, CancellationToken ct)
    {
        JsonElement message;
        try { message = JsonSerializer.Deserialize<JsonElement>(await BodyAsync(ct)); }
        catch (JsonException) { return BadRequest(); }

        var topic = _configuration["Ses:TopicArn"];
        // Le sujet d'abord : aucun appel sortant pour un message qui ne nous concerne pas.
        if (string.IsNullOrWhiteSpace(topic) || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("TopicArn", out var arn) || arn.GetString() != topic || !await sns.IsValidAsync(message, ct))
            return Unauthorized();

        switch (message.GetProperty("Type").GetString())
        {
            case "SubscriptionConfirmation":
                var confirmed = await sns.ConfirmAsync(message.GetProperty("SubscribeURL").GetString(), ct);
                _logger.LogInformation("Abonnement SNS des avis SES confirmé : {Confirmed}", confirmed);
                return confirmed ? Ok() : StatusCode(502);
            case "Notification":
                return await ApplyAsync(() => SesEvent.Read(message.GetProperty("Message").GetString()!), "ses", ct);
            default:
                return Ok();
        }
    }

    private async Task<IActionResult> ApplyAsync(Func<EmailIncident?> read, string provider, CancellationToken ct)
    {
        EmailIncident? incident;
        try { incident = read(); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            // Signé mais d'une forme inconnue : 200, sinon le fournisseur le renverrait sans fin.
            _logger.LogWarning("Avis {Provider} signé mais illisible ({Error})", provider, ex.GetType().Name);
            return Ok();
        }
        if (incident != null) await _suppressions.SuppressAsync(incident.Emails, incident.Reason, provider, ct);
        return Ok();
    }

    private async Task<string> BodyAsync(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }
}
