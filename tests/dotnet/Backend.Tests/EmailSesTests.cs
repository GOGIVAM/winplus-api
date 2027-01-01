using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Backend.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Resend puis SES en secours (Ses__Enabled=true) : vrai client du SDK, réponses
    /// d'un faux serveur SES local. EmailService est construit par l'injection de
    /// dépendances, comme en production.
    /// </summary>
    public partial class EmailFallbackTests
    {
        private const string SesOk = "{\"MessageId\":\"1\"}";

        private static SocketsHttpHandler NeverConnects() => new()
        {
            UseProxy = false,
            ConnectCallback = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); },
        };

        private EmailService SesService(int resendPort, int sesPort, Dictionary<string, string?>? extra = null,
            HttpMessageHandler? resendTransport = null, Action<IServiceCollection>? configure = null)
        {
            var factory = new Mock<IHttpClientFactory>(MockBehavior.Strict);
            factory.Setup(f => f.CreateClient("ResendClient")).Returns(() => ResendClient(resendPort, resendTransport));

            var settings = new Dictionary<string, string?>
            {
                ["Ses:Enabled"] = "true",
                ["AWS:Region"] = "eu-west-1",
                ["AWS:AccessKeyId"] = "AKIATEST",
                ["AWS:SecretAccessKey"] = "cle-aws-test",
                ["Resend:ApiKey"] = "re_test",
            };
            foreach (var (key, value) in extra ?? new()) settings[key] = value;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

            var services = new ServiceCollection().AddSesEmail(configuration);
            // Même enregistrement, transport local : aucun appel ne peut sortir du poste.
            if (services.Any(s => s.ServiceType == typeof(SesEmailSender)))
                services.AddSingleton(new SesEmailSender(configuration,
                    new ToLocal("email.eu-west-1.amazonaws.com", sesPort, new SocketsHttpHandler { UseProxy = false }),
                    TimeSpan.FromSeconds(2)));
            services
                .AddSingleton<IConfiguration>(configuration)
                .AddSingleton(factory.Object)
                .AddSingleton<ILogger<EmailService>>(_log)
                .AddSingleton(new Mock<INotificationPreferenceService>().Object)
                .AddTransient<EmailService>();
            configure?.Invoke(services);
            return services.BuildServiceProvider().GetRequiredService<EmailService>();
        }

        private static string AwsError(string message) => JsonSerializer.Serialize(new { message });

        [Fact]
        public async Task ResendAccepts_SesNotCalled()
        {
            using var resend = new FakeServer(false, (200, "{\"id\":\"1\"}"));
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.True(await Send(SesService(resend.Port, ses.Port)));
            Assert.Single(resend.Requests);
            Assert.Empty(ses.Requests);
        }

        [Theory]
        [InlineData(500, "application_error")]
        [InlineData(502, null)]
        [InlineData(503, "service_unavailable")]
        [InlineData(429, "rate_limit_exceeded")]
        [InlineData(429, "daily_quota_exceeded")]
        [InlineData(403, "monthly_quota_exceeded")]
        public async Task ResendUnavailableOrOverQuota_SentOnceBySes_MessageIsComplete(int status, string? name)
        {
            using var resend = new FakeServer(false, (status, name == null ? "<html>panne</html>" : $"{{\"name\":\"{name}\"}}"));
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.True(await Send(SesService(resend.Port, ses.Port), "parent@example.org"));
            Assert.Single(resend.Requests);

            var sent = Assert.Single(ses.Requests);
            Assert.Equal("/v2/email/outbound-emails", sent.Path);
            Assert.Contains("Credential=AKIATEST/", sent.Headers["Authorization"]);
            Assert.Contains("/eu-west-1/ses/", sent.Headers["Authorization"]);
            using var doc = JsonDocument.Parse(sent.Body);
            var root = doc.RootElement;
            Assert.Equal("WinPlus <support@winplus.cm>", root.GetProperty("FromEmailAddress").GetString());
            Assert.Equal("eleve@example.com", Assert.Single(root.GetProperty("Destination").GetProperty("ToAddresses").EnumerateArray()).GetString());
            Assert.Equal("parent@example.org", Assert.Single(root.GetProperty("ReplyToAddresses").EnumerateArray()).GetString());
            var simple = root.GetProperty("Content").GetProperty("Simple");
            Assert.Equal("Sujet secret", simple.GetProperty("Subject").GetProperty("Data").GetString());
            Assert.Equal("<p>Contenu secret é</p>", simple.GetProperty("Body").GetProperty("Html").GetProperty("Data").GetString());
            Assert.Equal("Contenu secret é", simple.GetProperty("Body").GetProperty("Text").GetProperty("Data").GetString());
            Assert.Equal("UTF-8", simple.GetProperty("Body").GetProperty("Html").GetProperty("Charset").GetString());
            Assert.Contains(_log.Lines, l => l.Contains("e***@example.com"));
            AssertLogsArePrivate();
        }

        [Theory]
        [InlineData(false)] // connexion refusée
        [InlineData(true)]  // délai de connexion dépassé
        public async Task ResendUnreachable_SentBySes(bool timeout)
        {
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.True(await Send(SesService(ClosedPort(), ses.Port, resendTransport: timeout ? NeverConnects() : null)));
            Assert.Single(ses.Requests);
        }

        [Theory]
        [InlineData(400, "validation_error")]
        [InlineData(401, "validation_error")]
        [InlineData(403, "validation_error")]
        [InlineData(422, "missing_required_field")]
        public async Task ResendRejects_NoFallback(int status, string name)
        {
            using var resend = new FakeServer(false, (status, $"{{\"name\":\"{name}\",\"message\":\"eleve@example.com\"}}"));
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.False(await Send(SesService(resend.Port, ses.Port)));
            Assert.Single(resend.Requests);
            Assert.Empty(ses.Requests);
            AssertLogsArePrivate();
        }

        [Theory]
        [InlineData(false)] // délai dépassé
        [InlineData(true)]  // connexion coupée
        public async Task NoAnswerAfterSending_ReplayedOnResendWithTheSameKey(bool cut)
        {
            using var resend = new FakeServer(cut, null, (200, "{\"id\":\"1\"}"));
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.True(await Send(SesService(resend.Port, ses.Port)));
            Assert.Equal(2, resend.Requests.Count);
            Assert.False(string.IsNullOrWhiteSpace(resend.Requests[0].Headers["Idempotency-Key"]));
            Assert.Equal(resend.Requests[0].Headers["Idempotency-Key"], resend.Requests[1].Headers["Idempotency-Key"]);
            Assert.Equal(resend.Requests[0].Body, resend.Requests[1].Body);
            Assert.Empty(ses.Requests);
        }

        [Theory]
        [InlineData(0)] // toujours sans réponse
        [InlineData(409)]
        [InlineData(500)]
        [InlineData(429)]
        public async Task NoAnswerThenReplayFails_NeverSentBySes(int replayStatus)
        {
            using var resend = new FakeServer(true, null, replayStatus == 0 ? null : (replayStatus, "{}"));
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.False(await Send(SesService(resend.Port, ses.Port)));
            Assert.Equal(2, resend.Requests.Count);
            Assert.Empty(ses.Requests);
        }

        [Fact]
        public async Task EachEmailHasItsOwnIdempotencyKey()
        {
            using var resend = new FakeServer(false, (200, "{}"));
            var svc = SesService(resend.Port, ClosedPort());
            await Send(svc);
            await Send(svc);
            Assert.NotEqual(resend.Requests[0].Headers["Idempotency-Key"], resend.Requests[1].Headers["Idempotency-Key"]);
        }

        [Theory]
        [InlineData(500, "InternalFailure", "x", "panne SES")]
        [InlineData(503, "ServiceUnavailable", "x", "panne SES")]
        [InlineData(429, "TooManyRequestsException", "Maximum sending rate exceeded", "quota")]
        [InlineData(400, "LimitExceededException", "Daily message quota exceeded", "quota")]
        [InlineData(400, "SendingPausedException", "x", "suspendu")]
        [InlineData(400, "MailFromDomainNotVerifiedException", "x", "MAIL FROM")]
        [InlineData(400, "MessageRejected", "Email address is not verified. The following identities failed the check in region EU-WEST-1: eleve@example.com", "bac à sable")]
        [InlineData(400, "MessageRejected", "Email address is not verified. The following identities failed the check in region EU-WEST-1: WinPlus <support@winplus.cm>", "identité d'expéditeur non vérifiée")]
        [InlineData(403, "AccessDeniedException", "User is not authorized to perform ses:SendEmail", "accès refusé")]
        [InlineData(400, "MessageRejected", "Email contains a virus", "refusé")]
        public async Task BothFail_ReturnsFalse_AfterOneSesAttempt(int status, string code, string message, string logged)
        {
            using var resend = new FakeServer(false, (503, "{}"));
            using var ses = new FakeServer(false, (status, AwsError(message))) { AmznErrorType = code };
            Assert.False(await Send(SesService(resend.Port, ses.Port)));
            Assert.Single(ses.Requests); // pas de relance par le SDK
            Assert.Contains(_log.Lines, l => l.Contains(logged) && l.Contains(code));
            AssertLogsArePrivate();
        }

        [Theory]
        [InlineData("desactive")]
        [InlineData("")]
        [InlineData(null)]
        public async Task ResendDisabled_SesAlone(string? resendKey)
        {
            using var resend = new FakeServer(false, (200, "{}"));
            using var ses = new FakeServer(false, (200, SesOk), (503, "{}"));
            var svc = SesService(resend.Port, ses.Port, new() { ["Resend:ApiKey"] = resendKey });
            Assert.True(await Send(svc));
            Assert.False(await Send(svc)); // SES en panne
            Assert.Equal(2, ses.Requests.Count);
            Assert.Empty(resend.Requests);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("false")]
        [InlineData("")]
        [InlineData("oui")]
        public async Task SesNotEnabled_NeverCalled_EvenWithResendDisabled(string? enabled)
        {
            using var resend = new FakeServer(false, (503, "{}"));
            using var ses = new FakeServer(false, (200, SesOk));
            var svc = SesService(resend.Port, ses.Port, new() { ["Ses:Enabled"] = enabled, ["Resend:ApiKey"] = "desactive" });
            Assert.False(await Send(svc));
            Assert.Empty(ses.Requests);
            Assert.Equal("Bearer desactive", Assert.Single(resend.Requests).Headers["Authorization"]);
        }

        [Fact]
        public async Task Integration_WithoutRedirect_NothingSentByAnyone()
        {
            using var resend = new FakeServer(false, (200, "{}"));
            using var ses = new FakeServer(false, (200, SesOk));
            var svc = SesService(resend.Port, ses.Port, new() { ["WINPLUS_ENV"] = "integration", ["EMAIL_REDIRECT_TO"] = " " });
            Assert.True(await Send(svc));
            Assert.True(await svc.SendPasswordResetAsync("eleve@example.com", "Awa", "jeton"));
            Assert.Empty(resend.Requests);
            Assert.Empty(ses.Requests);
        }

        [Fact]
        public async Task Integration_WithRedirect_OnlyTheRedirectAddressReceives_OnEveryProvider()
        {
            using var resend = new FakeServer(false, (503, "{}"));
            using var ses = new FakeServer(false, (200, SesOk));
            var svc = SesService(resend.Port, ses.Port, new() { ["WINPLUS_ENV"] = "integration", ["EMAIL_REDIRECT_TO"] = "boite@winplus.cm" });
            Assert.True(await Send(svc));

            using var doc = JsonDocument.Parse(Assert.Single(ses.Requests).Body);
            var destination = doc.RootElement.GetProperty("Destination");
            Assert.Equal("boite@winplus.cm", Assert.Single(destination.GetProperty("ToAddresses").EnumerateArray()).GetString());
            Assert.Equal("ToAddresses", Assert.Single(destination.EnumerateObject()).Name); // ni copie ni copie cachée
            Assert.Equal("[INTÉGRATION → eleve@example.com] Sujet secret",
                doc.RootElement.GetProperty("Content").GetProperty("Simple").GetProperty("Subject").GetProperty("Data").GetString());
            Assert.Contains("\"to\":[\"boite@winplus.cm\"]", Assert.Single(resend.Requests).Body);
        }

        [Fact]
        public async Task PlainText_KeepsLinksAndDropsMarkup()
        {
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.True(await SesService(1, ses.Port, new() { ["Resend:ApiKey"] = "desactive" }).SendPasswordResetAsync("eleve@example.com", "Awa", "jeton-123"));
            using var doc = JsonDocument.Parse(Assert.Single(ses.Requests).Body);
            var text = doc.RootElement.GetProperty("Content").GetProperty("Simple").GetProperty("Body").GetProperty("Text").GetProperty("Data").GetString()!;
            Assert.Contains("Awa", text);
            Assert.Contains("jeton-123", text);
            Assert.Contains("(https://", text);
            Assert.DoesNotContain("<", text);
            Assert.DoesNotContain("font-family", text);
        }

        [Fact]
        public async Task SuppressedAddress_NothingSent_EvenForAccountEmails()
        {
            using var resend = new FakeServer(false, (200, "{}"));
            var blocked = new Mock<IEmailSuppressionService>();
            blocked.Setup(b => b.IsSuppressedAsync("eleve@example.com", It.IsAny<CancellationToken>())).ReturnsAsync(true);
            Assert.False(await Send(SesService(resend.Port, ClosedPort(), configure: s => s.AddSingleton(blocked.Object))));
            Assert.Empty(resend.Requests);
            AssertLogsArePrivate();
        }

        [Fact]
        public void Mime_AccentsEncoded_NoHeaderInjection_BothVersionsReadable()
        {
            var subject = "Épreuves corrigées : été 2027, mathématiques et français pour la classe de Terminale\r\nBcc: pirate@example.com";
            var mime = Encoding.ASCII.GetString(SesEmailSender.BuildMime("WinPlus <support@winplus.cm>", "eleve@example.com", subject,
                "<p>Contenu é</p>", "parent@example.org", new Dictionary<string, string> { ["X-Test"] = "a\r\nBcc: pirate@example.com" }));
            var head = mime[..mime.IndexOf("\r\n\r\n", StringComparison.Ordinal)];
            Assert.DoesNotContain("\r\nBcc:", head);
            Assert.Contains("From: WinPlus <support@winplus.cm>\r\n", head);
            Assert.Contains("Reply-To: parent@example.org\r\n", head);
            Assert.All(head.Split("\r\n"), l => Assert.True(l.Length <= 90, l));
            var words = System.Text.RegularExpressions.Regex.Matches(head, @"=\?UTF-8\?B\?([^?]+)\?=");
            Assert.True(words.Count > 1);
            Assert.Equal(subject.Replace("\r\n", " "), string.Concat(words.Select(w => Encoding.UTF8.GetString(Convert.FromBase64String(w.Groups[1].Value)))));
            Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("<p>Contenu é</p>")), mime);
            Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("Contenu é")), mime);
        }

        [Fact]
        public async Task Unsubscribe_InHeadersAndBody_OnBothProviders_NeverOnAccountEmails()
        {
            using var resend = new FakeServer(false, (503, "{}"));
            using var ses = new FakeServer(false, (200, SesOk));
            var links = new Mock<IEmailUnsubscribeService>();
            links.Setup(l => l.CreateAsync("eleve@example.com", NotificationCategory.Newsletters, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UnsubscribeLinks("https://winplus.cm/unsubscribe?t=j", "https://api.winplus.cm/u?t=j"));
            var prefs = new Mock<INotificationPreferenceService>();
            prefs.Setup(p => p.FilterEmailsAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<NotificationCategory>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((IEnumerable<string> e, NotificationCategory _, CancellationToken _) => e.ToList());
            var svc = SesService(resend.Port, ses.Port, configure: s => s.AddSingleton(links.Object).AddSingleton(prefs.Object));
            Assert.True(await svc.SendGenericEmailAsync("eleve@example.com", "s", "<html><body>x</body></html>", NotificationCategory.Newsletters));
            Assert.True(await Send(svc));

            using var byResend = JsonDocument.Parse(resend.Requests[0].Body);
            Assert.Equal("<https://api.winplus.cm/u?t=j>", byResend.RootElement.GetProperty("headers").GetProperty("List-Unsubscribe").GetString());
            Assert.Equal("List-Unsubscribe=One-Click", byResend.RootElement.GetProperty("headers").GetProperty("List-Unsubscribe-Post").GetString());
            Assert.Contains("https://winplus.cm/unsubscribe?t=j", byResend.RootElement.GetProperty("html").GetString());
            using var bySes = JsonDocument.Parse(ses.Requests[0].Body);
            var mime = Encoding.ASCII.GetString(bySes.RootElement.GetProperty("Content").GetProperty("Raw").GetProperty("Data").GetBytesFromBase64());
            Assert.Contains("\r\nList-Unsubscribe: <https://api.winplus.cm/u?t=j>\r\n", mime);
            Assert.Contains("\r\nList-Unsubscribe-Post: List-Unsubscribe=One-Click\r\n", mime);
            Assert.DoesNotContain("\"Raw\"", ses.Requests[1].Body);

            Assert.DoesNotContain("List-Unsubscribe", resend.Requests[1].Body);
            Assert.DoesNotContain("List-Unsubscribe", ses.Requests[1].Body);
        }
    }
}
