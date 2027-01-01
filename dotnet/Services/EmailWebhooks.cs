using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Backend.Services;

/// <summary>Adresses à bloquer, lues dans l'avis d'un fournisseur.</summary>
public sealed record EmailIncident(string Reason, IReadOnlyList<string> Emails);

/// <summary>Avis de Resend, signés selon Svix (en-têtes svix-id, svix-timestamp, svix-signature).</summary>
public static class ResendWebhook
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public static bool IsValid(string? secret, string? id, string? timestamp, string? signatures, string body, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrEmpty(id) || string.IsNullOrEmpty(signatures)
            || !long.TryParse(timestamp, out var seconds) || Math.Abs(now.ToUnixTimeSeconds() - seconds) > Tolerance.TotalSeconds)
            return false;
        byte[] key;
        try { key = Convert.FromBase64String(secret.Trim().Replace("whsec_", "")); }
        catch (FormatException) { return false; }

        var expected = Encoding.UTF8.GetBytes(Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{id}.{timestamp}.{body}"))));
        // Plusieurs signatures possibles pendant un changement de clé : « v1,xxx v1,yyy ».
        return signatures.Split(' ').Any(s => s.StartsWith("v1,", StringComparison.Ordinal)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(s[3..]), expected));
    }

    /// <summary>Null pour un avis sans suite : remis, ouvert, retardé, erreur passagère.</summary>
    public static EmailIncident? Read(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var type = root.GetProperty("type").GetString();
        if (type is not ("email.bounced" or "email.complained")) return null;
        var data = root.GetProperty("data");
        // Boîte pleine ou serveur indisponible : pas de blocage.
        if (type == "email.bounced" && data.TryGetProperty("bounce", out var bounce) && bounce.TryGetProperty("type", out var kind)
            && kind.GetString() is "Transient" or "Temporary" or "Undetermined")
            return null;
        var emails = data.GetProperty("to").EnumerateArray().Select(e => e.GetString()!).ToList();
        return new(type == "email.bounced" ? EmailSuppressionService.Bounce : EmailSuppressionService.Complaint, emails);
    }
}

/// <summary>Avis d'Amazon SES, contenu du champ Message d'une notification SNS.</summary>
public static class SesEvent
{
    public static EmailIncident? Read(string message)
    {
        using var doc = JsonDocument.Parse(message);
        var root = doc.RootElement;
        // « eventType » par un jeu de configuration, « notificationType » par l'identité.
        var type = (root.TryGetProperty("eventType", out var e) || root.TryGetProperty("notificationType", out e)) ? e.GetString() : null;
        if (type == "Bounce" && root.GetProperty("bounce") is var bounce && bounce.GetProperty("bounceType").GetString() == "Permanent")
            return new(EmailSuppressionService.Bounce, Addresses(bounce, "bouncedRecipients"));
        if (type == "Complaint")
            return new(EmailSuppressionService.Complaint, Addresses(root.GetProperty("complaint"), "complainedRecipients"));
        return null;
    }

    private static List<string> Addresses(JsonElement parent, string name) =>
        parent.GetProperty(name).EnumerateArray().Select(r => r.GetProperty("emailAddress").GetString()!).ToList();
}

/// <summary>Vérifie qu'un message vient bien d'Amazon SNS, et confirme l'abonnement du sujet attendu.</summary>
public sealed class SnsMessageVerifier
{
    // \z et non $ : $ accepterait un retour à la ligne final.
    private static readonly Regex AmazonHost = new(@"\Asns\.[a-z0-9-]+\.amazonaws\.com\z");
    private readonly HttpClient _http;

    public SnsMessageVerifier(HttpClient http) => _http = http;

    private static bool IsAmazon(string? url, out Uri uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri!) && uri.Scheme == "https" && uri.IsDefaultPort && AmazonHost.IsMatch(uri.Host);

    public async Task<bool> IsValidAsync(JsonElement message, CancellationToken ct = default)
    {
        string? Get(string name) => message.TryGetProperty(name, out var v) ? v.GetString() : null;
        if (!IsAmazon(Get("SigningCertURL"), out var certUrl) || !certUrl.AbsolutePath.EndsWith(".pem", StringComparison.Ordinal)) return false;
        var fields = Get("Type") == "Notification"
            ? new[] { "Message", "MessageId", "Subject", "Timestamp", "TopicArn", "Type" }
            : new[] { "Message", "MessageId", "SubscribeURL", "Timestamp", "Token", "TopicArn", "Type" };
        var text = string.Concat(fields.Where(f => Get(f) != null).Select(f => $"{f}\n{Get(f)}\n"));
        try
        {
            using var certificate = X509Certificate2.CreateFromPem(await _http.GetStringAsync(certUrl, ct));
            using var key = certificate.GetRSAPublicKey();
            return key != null && key.VerifyData(Encoding.UTF8.GetBytes(text), Convert.FromBase64String(Get("Signature") ?? ""),
                Get("SignatureVersion") == "2" ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>À n'appeler qu'après IsValidAsync.</summary>
    public async Task<bool> ConfirmAsync(string? subscribeUrl, CancellationToken ct = default) =>
        IsAmazon(subscribeUrl, out var uri) && (await _http.GetAsync(uri, ct)).IsSuccessStatusCode;
}
