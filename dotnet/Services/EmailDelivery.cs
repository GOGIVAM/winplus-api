using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backend.Services;

/// <summary>
/// Remise d'un e-mail au fournisseur : Resend d'abord, puis Amazon SES en secours
/// si Ses:Enabled=true. Sans SES : un seul essai Resend.
///
/// Bascule vers SES seulement si Resend n'a certainement pas pris le message :
///  - requête jamais partie (DNS, connexion, TLS, délai de connexion) ;
///  - réponse 5xx ou 429, ou quota d'envoi atteint (daily/monthly_quota_exceeded).
/// Pas de bascule sur les autres 4xx (adresse, contenu, clé refusés).
///
/// Requête partie mais sans réponse (délai dépassé, connexion coupée) : Resend a
/// peut-être accepté le message. On rejoue UNE fois chez Resend avec la même clé
/// d'idempotence (24 h chez eux : jamais deux envois), et on ne bascule pas quel
/// que soit le résultat, car SES ne connaît pas cette clé et créerait un doublon.
/// </summary>
internal sealed class EmailDelivery
{
    private const string ResendUrl = "https://api.resend.com/emails";

    private readonly HttpClient? _resend;
    private readonly SesEmailSender? _ses;
    private readonly ILogger _logger;

    /// <param name="resend">Client portant déjà la clé Resend, ou null si Resend est désactivé.</param>
    /// <param name="ses">Null si SES n'est pas activé.</param>
    public EmailDelivery(HttpClient? resend, SesEmailSender? ses, ILogger logger)
    {
        _resend = resend;
        _ses = ses;
        _logger = logger;
    }

    internal enum Outcome { Sent, Refused, Unavailable, Unknown }

    /// <param name="unsubscribeUrl">Adresse de désabonnement en un clic (RFC 8058), absente des e-mails de compte.</param>
    public async Task<bool> SendAsync(string from, string to, string subject, string html, string? replyTo, string? unsubscribeUrl = null)
    {
        replyTo = string.IsNullOrWhiteSpace(replyTo) ? null : replyTo.Trim();
        var recipient = MaskAddress(to);
        var headers = unsubscribeUrl == null ? null : new Dictionary<string, string>
        {
            ["List-Unsubscribe"] = $"<{unsubscribeUrl}>",
            ["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click",
        };

        if (_resend != null)
        {
            // Clés telles que l'API Resend les attend (reply_to en snake_case).
            var payload = new Dictionary<string, object>
            {
                ["from"]    = from,
                ["to"]      = new[] { to },
                ["subject"] = subject,
                ["html"]    = html,
            };
            if (replyTo != null)
                payload["reply_to"] = new[] { replyTo };
            if (headers != null)
                payload["headers"] = headers;
            var body = JsonSerializer.SerializeToUtf8Bytes(payload);

            if (_ses == null)
                return await TryResendAsync(_resend, body, null, recipient) == Outcome.Sent;

            var idempotencyKey = Guid.NewGuid().ToString();
            var outcome = await TryResendAsync(_resend, body, idempotencyKey, recipient);
            if (outcome == Outcome.Unknown)
            {
                _logger.LogWarning("Resend sans réponse pour {Recipient} : nouvel essai avec la même clé d'idempotence", recipient);
                return await TryResendAsync(_resend, body, idempotencyKey, recipient) == Outcome.Sent;
            }
            if (outcome != Outcome.Unavailable)
                return outcome == Outcome.Sent;
            _logger.LogWarning("Resend indisponible pour {Recipient} : envoi par SES", recipient);
        }

        if (_ses != null)
            return await _ses.TrySendAsync(from, to, subject, html, replyTo, headers, recipient, _logger) == Outcome.Sent;
        _logger.LogError("Email non envoyé à {Recipient} : aucun fournisseur configuré", recipient);
        return false;
    }

    private async Task<Outcome> TryResendAsync(HttpClient client, byte[] body, string? idempotencyKey, string recipient)
    {
        using var content = new TrackedJsonContent(body);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, ResendUrl) { Content = content };
            if (idempotencyKey != null)
                request.Headers.Add("Idempotency-Key", idempotencyKey);

            using var response = await client.SendAsync(request);
            if (response.IsSuccessStatusCode)
            {
                _logger.LogInformation("Email envoyé via Resend à {Recipient}", recipient);
                return Outcome.Sent;
            }

            // Seul le nom de l'erreur est journalisé : le message peut citer l'adresse.
            var error = ReadCode(await response.Content.ReadAsStringAsync(), root => root.GetProperty("name"));
            _logger.LogError("Resend a refusé l'email pour {Recipient} : {Status} {Error}", recipient, (int)response.StatusCode, error);

            return (int)response.StatusCode >= 500
                   || response.StatusCode == HttpStatusCode.TooManyRequests
                   || error is "daily_quota_exceeded" or "monthly_quota_exceeded"
                ? Outcome.Unavailable
                : Outcome.Refused;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur envoi email Resend vers {Recipient} (requête partie : {Started})", recipient, content.Started);
            return content.Started ? Outcome.Unknown : Outcome.Unavailable;
        }
    }

    /// <summary>Code d'erreur du fournisseur, ou « inconnu » s'il est absent ou n'a pas la forme d'un code.</summary>
    private static string ReadCode(string body, Func<JsonElement, JsonElement> select)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var code = select(doc.RootElement).GetString();
            return code != null && Regex.IsMatch(code, @"\A[A-Za-z0-9_.]{1,80}\z") ? code : "inconnu";
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return "inconnu";
        }
    }

    /// <summary>« eleve@example.com » devient « e***@example.com » pour les journaux.</summary>
    internal static string MaskAddress(string? address)
    {
        var at = address?.LastIndexOf('@') ?? -1;
        return at < 1 ? "***" : $"{address![0]}***{address[at..]}";
    }

    /// <summary>
    /// Corps JSON qui retient si son écriture a commencé. HttpClient ne l'écrit
    /// qu'une fois la connexion établie : tant que Started est faux, le
    /// fournisseur n'a pas pu recevoir le message.
    /// </summary>
    private sealed class TrackedJsonContent : HttpContent
    {
        private readonly byte[] _body;
        public bool Started { get; private set; }

        public TrackedJsonContent(byte[] body)
        {
            _body = body;
            Headers.ContentType = new("application/json") { CharSet = "utf-8" };
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _body.Length;
            return true;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            Started = true;
            return stream.WriteAsync(_body, cancellationToken).AsTask();
        }
    }
}
