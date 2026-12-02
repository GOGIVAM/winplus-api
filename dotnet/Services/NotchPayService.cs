using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

public class NotchPayConfig
{
    public string PublicKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string WebhookSecret { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = "https://api.notchpay.co";
    public string CallbackUrl { get; set; } = string.Empty;
    public string Currency { get; set; } = "XAF";
}

public class NotchPayInitiateRequest
{
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "XAF";
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
}

public class NotchPayInitiateResponse
{
    public string? Status { get; set; }
    public string? Message { get; set; }
    public NotchPayTransaction? Transaction { get; set; }
    public string? AuthorizationUrl { get; set; }
}

public class NotchPayTransaction
{
    public string? Reference { get; set; }
    public string? Status { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public string? Operator { get; set; }
    public string? Phone { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? FailureCode { get; set; }
    public string? FailureMessage { get; set; }
}

/// <summary>Transfert sortant NotchPay (API /transfers, Module 2 du lot 2).</summary>
public class NotchPayTransfer
{
    public string? Id { get; set; }
    public string? Reference { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    /// <summary>pending | processing | complete | failed | canceled (documentation NotchPay).</summary>
    public string? Status { get; set; }
    public string? Channel { get; set; }
    public string? FailureReason { get; set; }
    public string? FailureMessage { get; set; }
    public DateTime? CompletedAt { get; set; }
}

public class NotchPayTransferRequest
{
    public decimal AmountXaf { get; set; }
    /// <summary>cm.mtn | cm.orange.</summary>
    public string Channel { get; set; } = "cm.mtn";
    public string BeneficiaryName { get; set; } = string.Empty;
    public string? BeneficiaryEmail { get; set; }
    /// <summary>Numéro au format 237XXXXXXXXX ; le « + » est ajouté à l'envoi.</summary>
    public string BeneficiaryPhone { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>
/// Refus explicite de NotchPay (réponse 4xx) : le transfert n'a pas été créé.
/// À distinguer d'une panne ou d'un délai dépassé (HttpRequestException,
/// TaskCanceledException), après lesquels le transfert a pu être créé.
/// </summary>
public class NotchPayTransferRejectedException : Exception
{
    public int StatusCode { get; }
    public NotchPayTransferRejectedException(int statusCode, string message) : base(message) => StatusCode = statusCode;
}

public interface INotchPayService
{
    Task<NotchPayInitiateResponse> InitiatePaymentAsync(string phone, decimal amount, int orderId, string description, string customerEmail, string customerName, string channel, string referencePrefix = "WP");
    Task<NotchPayTransaction> GetTransactionStatusAsync(string reference);
    bool VerifyWebhookSignature(string payload, string signature);

    /// <summary>
    /// Crée un transfert Mobile Money (POST /transfers). Un seul envoi, sans
    /// nouvelle tentative automatique : rejouer un POST de transfert après une
    /// réponse perdue risquerait un second virement. La réconciliation passe
    /// par <see cref="GetTransferAsync"/> avec la référence de l'application.
    /// </summary>
    Task<NotchPayTransfer> CreateTransferAsync(NotchPayTransferRequest request);

    /// <summary>Statut d'un transfert par identifiant ou référence (GET /transfers/{id}) ; null si inconnu de NotchPay (404).</summary>
    Task<NotchPayTransfer?> GetTransferAsync(string idOrReference);
}

public class NotchPayService : INotchPayService
{
    private readonly HttpClient _httpClient;
    private readonly NotchPayConfig _config;
    private readonly INtfyService _ntfy;
    private readonly ILogger<NotchPayService> _logger;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public NotchPayService(IHttpClientFactory httpClientFactory, NotchPayConfig config, INtfyService ntfy, ILogger<NotchPayService> logger)
    {
        _httpClient = httpClientFactory.CreateClient("NotchPayClient");
        _config = config;
        _ntfy = ntfy;
        _logger = logger;
    }

    public async Task<NotchPayInitiateResponse> InitiatePaymentAsync(string phone, decimal amount, int orderId, string description, string customerEmail, string customerName, string channel, string referencePrefix = "WP")
    {
        var reference = $"{referencePrefix}-{orderId}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

        // NotchPay exige le format E.164 (+237XXXXXXXXX). Avant : on ajoutait
        // seulement « + » devant ce qui arrivait ; un numéro saisi sans 237
        // (« 699 12 34 56 »), avec « 00237 » ou des espaces devenait invalide
        // et NotchPay répondait « Invalid CM Mobile Money ».
        var normalized = PhoneNumbers.CameroonMobileOrNull(phone)
            ?? throw new InvalidOperationException("Numéro Mobile Money invalide : saisis un numéro camerounais de 9 chiffres commençant par 6 (ex. 6 99 12 34 56).");
        var e164Phone = "+" + normalized;

        // Use UnsafeRelaxedJsonEscaping so '+' is not encoded as '+'
        var serializeOptions = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        // Step 1: Initialize the payment session with customer info
        var initPayload = new
        {
            amount      = (int)Math.Round(amount),
            currency    = _config.Currency,
            customer    = new { name = customerName, email = customerEmail, phone = e164Phone },
            reference   = reference,
            description = OperatorLabel(referencePrefix),
            callback    = _config.CallbackUrl
        };

        return await ExecuteWithRetryAsync(async () =>
        {
            var json = JsonSerializer.Serialize(initPayload, serializeOptions);
            // Pas de nom, d'e-mail ni de numéro complet dans les journaux.
            _logger.LogInformation("NotchPay step1 → ref={Ref} channel={Channel} phone={Phone} amount={Amount}",
                reference, channel, MaskPhone(e164Phone), (int)Math.Round(amount));
            var content = new StringContent(json, Encoding.UTF8, "application/json");

            var response = await _httpClient.PostAsync("/payments", content);
            var responseBody = await response.Content.ReadAsStringAsync();
            _logger.LogInformation("NotchPay step1 ← ref={Ref} status={Status}", reference, response.StatusCode);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("NotchPay step1 failed: {Status} {Body}", response.StatusCode, responseBody);
                if ((int)response.StatusCode < 500)
                    throw new InvalidOperationException($"NotchPay rejected request: {response.StatusCode}  {responseBody}");
                throw new HttpRequestException($"NotchPay error: {response.StatusCode}");
            }

            var initResult = JsonSerializer.Deserialize<NotchPayInitiateResponse>(responseBody, _jsonOptions)
                ?? throw new InvalidOperationException("Invalid NotchPay response");

            // Step 2: Charge via Mobile Money to trigger USSD push to customer phone
            var paymentRef = initResult.Transaction?.Reference ?? reference;
            var chargePayload = new { channel = channel, data = new { phone = e164Phone } };
            var chargeJson = JsonSerializer.Serialize(chargePayload, serializeOptions);
            _logger.LogInformation("NotchPay step2 → ref={Ref} channel={Channel} phone={Phone}",
                paymentRef, channel, MaskPhone(e164Phone));
            var chargeContent = new StringContent(chargeJson, Encoding.UTF8, "application/json");

            var chargeResponse = await _httpClient.PostAsync($"/payments/{Uri.EscapeDataString(paymentRef)}", chargeContent);
            var chargeBody = await chargeResponse.Content.ReadAsStringAsync();
            _logger.LogInformation("NotchPay step2 ← ref={Ref} status={Status}", paymentRef, chargeResponse.StatusCode);

            // Opérateur déduit du préfixe (PhoneNumbers.CameroonMobileMoneyChannel) :
            // la liste officielle des préfixes évolue (640, 68x…). Si NotchPay juge
            // le numéro invalide pour cet opérateur, on retente une fois avec l'autre.
            if ((int)chargeResponse.StatusCode == 422
                && chargeBody.Contains("Invalid CM Mobile Money", StringComparison.OrdinalIgnoreCase)
                && channel is "cm.mtn" or "cm.orange")
            {
                var other = channel == "cm.mtn" ? "cm.orange" : "cm.mtn";
                _logger.LogInformation("NotchPay step2 ↺ ref={Ref} retry channel={Channel}", paymentRef, other);
                var retryJson = JsonSerializer.Serialize(new { channel = other, data = new { phone = e164Phone } }, serializeOptions);
                chargeResponse = await _httpClient.PostAsync($"/payments/{Uri.EscapeDataString(paymentRef)}",
                    new StringContent(retryJson, Encoding.UTF8, "application/json"));
                chargeBody = await chargeResponse.Content.ReadAsStringAsync();
                _logger.LogInformation("NotchPay step2 ← ref={Ref} status={Status} (retry)", paymentRef, chargeResponse.StatusCode);
                if ((int)chargeResponse.StatusCode == 422 && chargeBody.Contains("Invalid CM Mobile Money", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Ce numéro n'est pas reconnu comme un compte Mobile Money MTN ou Orange. Vérifie le numéro ou utilise un autre compte Mobile Money.");
            }

            if (!chargeResponse.IsSuccessStatusCode)
            {
                _logger.LogWarning("NotchPay step2 failed: {Status} {Body}", chargeResponse.StatusCode, chargeBody);
                if ((int)chargeResponse.StatusCode < 500)
                    throw new InvalidOperationException($"NotchPay charge rejected: {chargeResponse.StatusCode}  {chargeBody}");
                throw new HttpRequestException($"NotchPay charge error: {chargeResponse.StatusCode}");
            }

            return initResult;
        });
    }

    public async Task<NotchPayTransaction> GetTransactionStatusAsync(string reference)
    {
        var response = await _httpClient.GetAsync($"/payments/{Uri.EscapeDataString(reference)}");
        var responseBody = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("NotchPay status check failed: {Status} {Body}", response.StatusCode, responseBody);
            if ((int)response.StatusCode < 500)
                throw new InvalidOperationException($"NotchPay rejected status request: {response.StatusCode}  {responseBody}");
            throw new HttpRequestException($"NotchPay error: {response.StatusCode}");
        }

        var result = JsonSerializer.Deserialize<NotchPayInitiateResponse>(responseBody, _jsonOptions);
        return result?.Transaction ?? throw new InvalidOperationException("Transaction not found in response");
    }

    public bool VerifyWebhookSignature(string payload, string signature)
    {
        if (string.IsNullOrEmpty(_config.WebhookSecret)) return false;

        var payloadBytes = Encoding.UTF8.GetBytes(payload);

        // Tentative 1 : clé complète hsk.xxx
        if (TryHmac(_config.WebhookSecret, payloadBytes, signature)) return true;

        // Tentative 2 : clé sans le préfixe "hsk." (certaines implémentations le strippent)
        var dotIdx = _config.WebhookSecret.IndexOf('.');
        var stripped = dotIdx >= 0 ? _config.WebhookSecret[(dotIdx + 1)..] : _config.WebhookSecret;
        if (stripped != _config.WebhookSecret && TryHmac(stripped, payloadBytes, signature)) return true;

        // Tentative 3 : SecretKey (sk.xxx) comme clé de signature
        if (!string.IsNullOrEmpty(_config.SecretKey) && TryHmac(_config.SecretKey, payloadBytes, signature)) return true;

        using var hmacLog = new HMACSHA256(Encoding.UTF8.GetBytes(_config.WebhookSecret));
        var expectedHex = Convert.ToHexString(hmacLog.ComputeHash(payloadBytes)).ToLowerInvariant();
        _logger.LogWarning(
            "NotchPay webhook signature mismatch  receivedLen={RcvLen} received60={Rcv60} expectedHex60={Exp60}",
            signature?.Length,
            signature?.Length > 60 ? signature[..60] : signature,
            expectedHex.Length > 60 ? expectedHex[..60] : expectedHex);

        return false;
    }

    private static bool TryHmac(string key, byte[] payloadBytes, string signature)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key));
        var hash = hmac.ComputeHash(payloadBytes);
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        var b64 = Convert.ToBase64String(hash);
        return string.Equals(hex, signature?.ToLowerInvariant(), StringComparison.Ordinal)
            || string.Equals(b64, signature, StringComparison.OrdinalIgnoreCase);
    }

    // ── Transferts sortants (Module 2) ───────────────────────────────────

    private sealed class TransferEnvelope
    {
        public string? Status { get; set; }
        public string? Message { get; set; }
        public NotchPayTransfer? Transfer { get; set; }
    }

    /// <summary>
    /// Les routes de transfert exigent, en plus de la clé publique déjà posée
    /// sur le client HTTP, la clé privée dans l'en-tête X-Grant (documentation
    /// NotchPay, « Transfers API »), et l'IP du serveur doit être autorisée
    /// dans le tableau de bord NotchPay.
    /// </summary>
    private HttpRequestMessage TransferRequest(HttpMethod method, string path, HttpContent? content = null)
    {
        var message = new HttpRequestMessage(method, path) { Content = content };
        if (!string.IsNullOrEmpty(_config.SecretKey))
            message.Headers.TryAddWithoutValidation("X-Grant", _config.SecretKey);
        return message;
    }

    public async Task<NotchPayTransfer> CreateTransferAsync(NotchPayTransferRequest request)
    {
        var phone = request.BeneficiaryPhone.StartsWith('+') ? request.BeneficiaryPhone : $"+{request.BeneficiaryPhone}";
        var payload = new
        {
            // XAF sans sous-unité : entier, jamais de décimale (décision §4.E).
            amount = (int)Math.Round(request.AmountXaf, 0, MidpointRounding.AwayFromZero),
            currency = _config.Currency,
            beneficiary_data = new
            {
                name = request.BeneficiaryName,
                phone,
                email = request.BeneficiaryEmail,
                country = "CM",
            },
            channel = request.Channel,
            description = UssdText(request.Description),
            reference = request.Reference,
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        using var message = TransferRequest(HttpMethod.Post, "/transfers", new StringContent(json, Encoding.UTF8, "application/json"));
        using var response = await _httpClient.SendAsync(message);
        var body = await response.Content.ReadAsStringAsync();
        _logger.LogInformation("NotchPay transfert ← ref={Ref} status={Status}", request.Reference, response.StatusCode);

        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"NotchPay transfer error: {response.StatusCode}");
        if (!response.IsSuccessStatusCode)
            throw new NotchPayTransferRejectedException((int)response.StatusCode, ExtractMessage(body) ?? $"Transfert refusé ({(int)response.StatusCode})");

        var envelope = JsonSerializer.Deserialize<TransferEnvelope>(body, _jsonOptions);
        return envelope?.Transfer ?? new NotchPayTransfer { Reference = request.Reference, Status = "pending" };
    }

    public async Task<NotchPayTransfer?> GetTransferAsync(string idOrReference)
    {
        using var message = TransferRequest(HttpMethod.Get, $"/transfers/{Uri.EscapeDataString(idOrReference)}");
        using var response = await _httpClient.SendAsync(message);
        var body = await response.Content.ReadAsStringAsync();

        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if ((int)response.StatusCode >= 500)
            throw new HttpRequestException($"NotchPay transfer status error: {response.StatusCode}");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"NotchPay rejected transfer status request: {response.StatusCode}");

        return JsonSerializer.Deserialize<TransferEnvelope>(body, _jsonOptions)?.Transfer;
    }

    private string? ExtractMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Libellé inséré par l'opérateur dans « Vous souhaitez payer 250 FCFA de … »
    /// et « pour un achat de … auprès de … » : un groupe nominal sans accent
    /// (les opérateurs les suppriment) et commençant par une consonne, pour
    /// que la phrase de l'opérateur reste correcte.
    /// </summary>
    public static string OperatorLabel(string? referencePrefix) => referencePrefix switch
    {
        "TBK"  => "cours particulier WinPlus",
        "TEN"  => "cours particuliers WinPlus",
        "SESS" => "session de cours WinPlus",
        _      => "contenus WinPlus",
    };
    /// <summary>
    /// Libellé lu par l'opérateur dans le message de confirmation Mobile Money :
    /// les opérateurs suppriment les lettres accentuées (« Épreuves » devenait
    /// « preuves »). On retire donc les accents, on garde lettres, chiffres et
    /// ponctuation simple, et on limite la longueur.
    /// </summary>
    public static string UssdText(string? text, int max = 60)
    {
        if (string.IsNullOrWhiteSpace(text)) return "WinPlus";
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (ch < 128 && (char.IsLetterOrDigit(ch) || " -.,:'()/+".IndexOf(ch) >= 0)) sb.Append(ch);
            else if (ch is '\u2013' or '\u2014') sb.Append('-');
            else sb.Append(' ');
        }
        var clean = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        if (clean.Length == 0) return "WinPlus";
        return clean.Length <= max ? clean : clean[..max].TrimEnd();
    }

    /// <summary>+237656478741 → +237******741 : assez pour le support, rien d'exploitable.</summary>
    public static string MaskPhone(string? phone)
    {
        if (string.IsNullOrEmpty(phone) || phone.Length <= 7) return "***";
        return phone[..4] + new string('*', phone.Length - 7) + phone[^3..];
    }

    private async Task<T> ExecuteWithRetryAsync<T>(Func<Task<T>> action)
    {
        var delays = new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) };

        for (int attempt = 0; attempt <= delays.Length; attempt++)
        {
            try
            {
                return await action();
            }
            catch (HttpRequestException ex) when (attempt < delays.Length)
            {
                _logger.LogWarning("NotchPay attempt {Attempt} failed: {Message}. Retrying in {Delay}s",
                    attempt + 1, ex.Message, delays[attempt].TotalSeconds);
                await Task.Delay(delays[attempt]);
            }
        }

        _ = _ntfy.PublishAdminAsync(
            "Service NotchPay indisponible",
            "NotchPay est inaccessible après 3 tentatives. Vérifier la connectivité API.",
            "urgent",
            new[] { "rotating_light", "credit_card" });

        throw new InvalidOperationException("NotchPay service unavailable after 3 retries");
    }
}
