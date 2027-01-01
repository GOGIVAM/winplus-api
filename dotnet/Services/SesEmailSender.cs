using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Amazon;
using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using Outcome = Backend.Services.EmailDelivery.Outcome;

namespace Backend.Services;

/// <summary>
/// Envoi par Amazon SES (API v2), secours de Resend, actif seulement si Ses:Enabled=true. Région et
/// clés : AWS:Region, AWS:AccessKeyId, AWS:SecretAccessKey ; à défaut de clés,
/// la chaîne d'identifiants du SDK, comme le client S3.
///
/// Un seul essai par e-mail : les relances du SDK sont coupées, car SES n'a pas
/// de clé d'idempotence et une relance après expiration enverrait deux fois.
/// </summary>
public sealed class SesEmailSender : IDisposable
{
    // Codes 4xx qui tiennent au compte ou au débit, pas au message.
    private static readonly HashSet<string> AccountErrors = new(StringComparer.OrdinalIgnoreCase)
    {
        "TooManyRequestsException", "LimitExceededException", "Throttling", "ThrottlingException",
        "AccountSuspendedException", "SendingPausedException", "MailFromDomainNotVerifiedException",
    };

    // Suit l'envoi en cours à travers le SDK, qui ne dit pas si la requête est partie.
    private static readonly AsyncLocal<SendState?> Current = new();

    private readonly HttpClient _http;
    private readonly Lazy<IAmazonSimpleEmailServiceV2> _client;

    /// <param name="transport">Transport HTTP de remplacement (tests).</param>
    /// <param name="timeout">Délai total d'un envoi, 15 s par défaut comme les autres fournisseurs.</param>
    public SesEmailSender(IConfiguration configuration, HttpMessageHandler? transport = null, TimeSpan? timeout = null)
    {
        _http = new HttpClient(new TrackingHandler(transport ?? new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }))
        { Timeout = timeout ?? TimeSpan.FromSeconds(15) };

        // Créé au premier envoi : des identifiants absents donnent un passage au
        // fournisseur suivant, pas un service d'e-mails impossible à construire.
        _client = new(() => CreateClient(configuration, _http), LazyThreadSafetyMode.PublicationOnly);
    }

    public static bool IsEnabled(IConfiguration configuration) =>
        bool.TryParse(configuration["Ses:Enabled"], out var enabled) && enabled;

    private static IAmazonSimpleEmailServiceV2 CreateClient(IConfiguration configuration, HttpClient http)
    {
        var region = Setting("AWS:Region") ?? Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-1";
        var config = new AmazonSimpleEmailServiceV2Config
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(region),
            MaxErrorRetry = 0,
            HttpClientFactory = new SingleClientFactory(http),
        };
        return Setting("AWS:AccessKeyId") is { } id && Setting("AWS:SecretAccessKey") is { } secret
            ? new AmazonSimpleEmailServiceV2Client(new BasicAWSCredentials(id, secret), config)
            : new AmazonSimpleEmailServiceV2Client(config);

        string? Setting(string key) => string.IsNullOrWhiteSpace(configuration[key]) ? null : configuration[key]!.Trim();
    }

    /// <summary>
    /// Unavailable (SES n'a certainement pas pris le message) :
    /// requête jamais partie, 5xx, limite ou quota, envoi suspendu, bac à sable,
    /// identité non vérifiée, accès refusé. Refused : message ou destinataire refusé.
    /// Unknown : requête partie sans réponse, l'e-mail a pu être envoyé.
    /// </summary>
    internal async Task<Outcome> TrySendAsync(string from, string to, string subject, string html, string? replyTo,
        IReadOnlyDictionary<string, string>? headers, string recipient, ILogger logger)
    {
        var state = new SendState();
        Current.Value = state;
        try
        {
            var request = new SendEmailRequest
            {
                FromEmailAddress = from,
                Destination = new Destination { ToAddresses = new List<string> { to } },
                // Cette version du SDK n'accepte pas d'en-têtes sur un message simple :
                // avec des en-têtes (désabonnement), le message part au format MIME.
                Content = headers is { Count: > 0 }
                    ? new EmailContent { Raw = new RawMessage { Data = new MemoryStream(BuildMime(from, to, subject, html, replyTo, headers)) } }
                    : new EmailContent
                    {
                        Simple = new Message
                        {
                            Subject = Utf8(subject),
                            Body = new Body { Html = Utf8(html), Text = Utf8(ToPlainText(html)) },
                        },
                    },
            };
            if (replyTo != null)
                request.ReplyToAddresses = new List<string> { replyTo };

            await _client.Value.SendEmailAsync(request);
            logger.LogInformation("Email envoyé via SES à {Recipient}", recipient);
            return Outcome.Sent;
        }
        catch (AmazonServiceException ex) when ((int)ex.StatusCode >= 400)
        {
            // Le message d'AWS peut citer l'adresse : on journalise le code et notre explication.
            var (outcome, reason) = Classify(ex, from);
            logger.LogError("SES a refusé l'email pour {Recipient} : {Status} {Error} ({Reason})",
                recipient, (int)ex.StatusCode, ex.ErrorCode, reason);
            return outcome;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erreur envoi email SES vers {Recipient} (requête partie : {Started})", recipient, state.Started);
            return state.Started ? Outcome.Unknown : Outcome.Unavailable;
        }
        finally
        {
            Current.Value = null;
        }
    }

    private static (Outcome, string) Classify(AmazonServiceException ex, string from)
    {
        if ((int)ex.StatusCode >= 500)
            return (Outcome.Unavailable, "panne SES");
        if (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return (Outcome.Unavailable, "accès refusé : vérifier les clés AWS et le droit ses:SendEmail");
        if (ex.StatusCode == HttpStatusCode.TooManyRequests || AccountErrors.Contains(ex.ErrorCode ?? ""))
            return (Outcome.Unavailable, "limite, quota, envoi suspendu ou domaine MAIL FROM non vérifié");

        // Même code « MessageRejected » pour un contenu refusé et pour une identité
        // non vérifiée : seul le texte les distingue.
        if (ex.ErrorCode is "MessageRejected" or "MessageRejectedException"
            && ex.Message.Contains("not verified", StringComparison.OrdinalIgnoreCase))
        {
            var address = from[(from.LastIndexOf('<') + 1)..].TrimEnd('>');
            return (Outcome.Unavailable, ex.Message.Contains(address, StringComparison.OrdinalIgnoreCase)
                ? "identité d'expéditeur non vérifiée dans cette région SES"
                : "destinataire non vérifié : compte SES encore en bac à sable");
        }
        return (Outcome.Refused, "message ou destinataire refusé");
    }

    /// <summary>Message MIME complet (texte et HTML en base64). SES ajoute Date, Message-ID et la signature DKIM.</summary>
    public static byte[] BuildMime(string from, string to, string subject, string html, string? replyTo, IReadOnlyDictionary<string, string> headers)
    {
        var boundary = "winplus-" + Guid.NewGuid().ToString("N");
        var mime = new StringBuilder();
        Header("From", EncodeAddress(from));
        Header("To", EncodeAddress(to));
        if (replyTo != null) Header("Reply-To", EncodeAddress(replyTo));
        Header("Subject", EncodeWords(subject));
        foreach (var (name, value) in headers) Header(name, value);
        Header("MIME-Version", "1.0");
        Header("Content-Type", $"multipart/alternative; boundary=\"{boundary}\"");
        Part("text/plain", ToPlainText(html));
        Part("text/html", html);
        mime.Append("\r\n--").Append(boundary).Append("--\r\n");
        return Encoding.ASCII.GetBytes(mime.ToString());

        // Un retour à la ligne dans une valeur ajouterait un en-tête : il est retiré.
        void Header(string name, string value) =>
            mime.Append(name).Append(": ").Append(Regex.Replace(value, @"(?>[\r\n]+)(?! =\?)", " ")).Append("\r\n");

        void Part(string type, string content) =>
            mime.Append("\r\n--").Append(boundary).Append("\r\nContent-Type: ").Append(type)
                .Append("; charset=UTF-8\r\nContent-Transfer-Encoding: base64\r\n\r\n")
                .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(content), Base64FormattingOptions.InsertLineBreaks));
    }

    private static string EncodeAddress(string address)
    {
        var at = address.LastIndexOf('<');
        return at <= 0 ? address : $"{EncodeWords(address[..at].Trim().Trim('"'))} {address[at..]}";
    }

    /// <summary>RFC 2047 : mots encodés de 75 caractères au plus, jamais coupés au milieu d'un caractère.</summary>
    private static string EncodeWords(string text)
    {
        text = Regex.Replace(text, @"[\r\n]+", " ");
        if (text.All(c => c is >= ' ' and <= '~')) return text;
        var words = new List<string>();
        var bytes = new List<byte>();
        foreach (var rune in text.EnumerateRunes())
        {
            var next = Encoding.UTF8.GetBytes(rune.ToString());
            if (bytes.Count + next.Length > 45) Flush();
            bytes.AddRange(next);
        }
        Flush();
        return string.Join("\r\n ", words);

        void Flush()
        {
            words.Add($"=?UTF-8?B?{Convert.ToBase64String(bytes.ToArray())}?=");
            bytes.Clear();
        }
    }

    private static Content Utf8(string data) => new() { Data = data, Charset = "UTF-8" };

    /// <summary>Version texte de l'e-mail : SES ne la déduit pas du HTML. Les liens gardent leur adresse.</summary>
    internal static string ToPlainText(string html)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.Singleline;
        var text = Regex.Replace(html, @"<!--.*?-->|<(head|style|script)\b.*?</\1>", "", options);
        text = Regex.Replace(text, @"\s+", " ");
        text = Regex.Replace(text, @"<a\b[^>]*?\bhref=""(?!mailto:)([^""]+)""[^>]*>(.*?)</a>", "$2 ($1)", options);
        text = Regex.Replace(text, @"<br\b[^>]*>|</(p|div|tr|table|h[1-6]|li)>", "\n", options);
        text = WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(text, @"</?td\b[^>]*>", " ", options), "<[^>]+>", "")).Replace("\u200C", "");
        var lines = text.Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    public void Dispose()
    {
        if (_client.IsValueCreated) _client.Value.Dispose();
        _http.Dispose();
    }

    private sealed class SendState { public volatile bool Started; }

    private sealed class SingleClientFactory : HttpClientFactory
    {
        private readonly HttpClient _client;
        public SingleClientFactory(HttpClient client) => _client = client;
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => _client;
        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;
        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => false;
    }

    private sealed class TrackingHandler : DelegatingHandler
    {
        public TrackingHandler(HttpMessageHandler inner) : base(inner) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Current.Value is { } state && request.Content is { } content)
                request.Content = new TrackedContent(content, state);
            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// Note le début de l'écriture du corps. HttpClient ne l'écrit qu'une fois la
    /// connexion établie : avant cela, SES n'a pas pu recevoir le message.
    /// </summary>
    private sealed class TrackedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly SendState _state;

        public TrackedContent(HttpContent inner, SendState state)
        {
            _inner = inner;
            _state = state;
            foreach (var header in inner.Headers)
                Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _inner.Headers.ContentLength ?? 0;
            return _inner.Headers.ContentLength.HasValue;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            _state.Started = true;
            return _inner.CopyToAsync(stream, context, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

public static class SesEmailRegistration
{
    /// <summary>Sans Ses:Enabled=true, rien n'est enregistré et Resend reste seul.</summary>
    public static IServiceCollection AddSesEmail(this IServiceCollection services, IConfiguration configuration)
        => SesEmailSender.IsEnabled(configuration)
            ? services.AddSingleton(new SesEmailSender(configuration))
            : services;
}
