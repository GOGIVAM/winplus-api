using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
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
    /// SES en premier fournisseur (Ses__Enabled=true) : vrai client du SDK, réponses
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

        private EmailService SesService(int sesPort, int resendPort, int smtp2GoPort, Dictionary<string, string?>? extra = null, HttpMessageHandler? sesTransport = null)
        {
            HttpClient Client(string host, int port)
                => new(new ToLocal(host, port, new SocketsHttpHandler { UseProxy = false })) { Timeout = TimeSpan.FromSeconds(2) };
            var factory = new Mock<IHttpClientFactory>(MockBehavior.Strict);
            factory.Setup(f => f.CreateClient("ResendClient")).Returns(() => Client("api.resend.com", resendPort));
            factory.Setup(f => f.CreateClient("Smtp2GoClient")).Returns(() => Client("api.smtp2go.com", smtp2GoPort));

            var settings = new Dictionary<string, string?>
            {
                ["Ses:Enabled"] = "true",
                ["AWS:Region"] = "eu-west-1",
                ["AWS:AccessKeyId"] = "AKIATEST",
                ["AWS:SecretAccessKey"] = "cle-aws-test",
                ["Resend:ApiKey"] = "re_test",
                ["Smtp2Go:ApiKey"] = "api-test",
            };
            foreach (var (key, value) in extra ?? new()) settings[key] = value;
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

            var services = new ServiceCollection().AddSesEmail(configuration);
            // Même enregistrement, transport local : aucun appel ne peut sortir du poste.
            if (services.Any(s => s.ServiceType == typeof(SesEmailSender)))
                services.AddSingleton(new SesEmailSender(configuration,
                    new ToLocal("email.eu-west-1.amazonaws.com", sesPort, sesTransport ?? new SocketsHttpHandler { UseProxy = false }),
                    TimeSpan.FromSeconds(2)));
            return services
                .AddSingleton<IConfiguration>(configuration)
                .AddSingleton(factory.Object)
                .AddSingleton<ILogger<EmailService>>(_log)
                .AddSingleton(new Mock<INotificationPreferenceService>().Object)
                .AddTransient<EmailService>()
                .BuildServiceProvider().GetRequiredService<EmailService>();
        }

        private static string AwsError(string message) => JsonSerializer.Serialize(new { message });

        [Fact]
        public async Task SesAccepts_OthersNotCalled_MessageIsComplete()
        {
            using var ses = new FakeServer(false, (200, SesOk));
            using var resend = new FakeServer(false, (200, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(SesService(ses.Port, resend.Port, smtp2Go.Port), "parent@example.org"));
            Assert.Empty(resend.Requests);
            Assert.Empty(smtp2Go.Requests);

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
            AssertLogsArePrivate();
        }

        [Theory]
        [InlineData(500, "InternalFailure", "x", "panne SES")]
        [InlineData(503, "ServiceUnavailable", "x", "panne SES")]
        [InlineData(429, "TooManyRequestsException", "Maximum sending rate exceeded", "quota")]
        [InlineData(400, "LimitExceededException", "Daily message quota exceeded", "quota")]
        [InlineData(400, "ThrottlingException", "Rate exceeded", "quota")]
        [InlineData(400, "SendingPausedException", "x", "suspendu")]
        [InlineData(400, "AccountSuspendedException", "x", "suspendu")]
        [InlineData(400, "MailFromDomainNotVerifiedException", "x", "MAIL FROM")]
        [InlineData(400, "MessageRejected", "Email address is not verified. The following identities failed the check in region EU-WEST-1: eleve@example.com", "bac à sable")]
        [InlineData(400, "MessageRejected", "Email address is not verified. The following identities failed the check in region EU-WEST-1: WinPlus <support@winplus.cm>", "identité d'expéditeur non vérifiée")]
        [InlineData(403, "AccessDeniedException", "User is not authorized to perform ses:SendEmail", "accès refusé")]
        [InlineData(403, "UnrecognizedClientException", "The security token included in the request is invalid.", "accès refusé")]
        public async Task SesUnavailable_OneAttempt_ThenResend(int status, string code, string message, string logged)
        {
            using var ses = new FakeServer(false, (status, AwsError(message))) { AmznErrorType = code };
            using var resend = new FakeServer(false, (200, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(SesService(ses.Port, resend.Port, smtp2Go.Port)));
            Assert.Single(ses.Requests); // pas de relance par le SDK
            Assert.Single(resend.Requests);
            Assert.Empty(smtp2Go.Requests);
            Assert.Contains(_log.Lines, l => l.Contains(logged) && l.Contains(code));
            AssertLogsArePrivate();
        }

        [Theory]
        [InlineData("BadRequestException", "Invalid email address eleve@example.com")]
        [InlineData("MessageRejected", "Email contains a virus")]
        public async Task SesRejectsTheMessage_NoFallback(string code, string message)
        {
            using var ses = new FakeServer(false, (400, AwsError(message))) { AmznErrorType = code };
            using var resend = new FakeServer(false, (200, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.False(await Send(SesService(ses.Port, resend.Port, smtp2Go.Port)));
            Assert.Single(ses.Requests);
            Assert.Empty(resend.Requests);
            Assert.Empty(smtp2Go.Requests);
            AssertLogsArePrivate();
        }

        [Theory]
        [InlineData(false)] // délai dépassé
        [InlineData(true)]  // connexion coupée
        public async Task SesNoAnswerAfterSending_NeverSentAgain(bool cut)
        {
            using var ses = new FakeServer(cut, null, (200, SesOk));
            using var resend = new FakeServer(false, (200, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.False(await Send(SesService(ses.Port, resend.Port, smtp2Go.Port)));
            Assert.Single(ses.Requests);
            Assert.Empty(resend.Requests);
            Assert.Empty(smtp2Go.Requests);
        }

        [Theory]
        [InlineData(false)] // connexion refusée
        [InlineData(true)]  // délai de connexion dépassé
        public async Task SesUnreachable_SentByResend(bool timeout)
        {
            using var resend = new FakeServer(false, (200, "{}"));
            Assert.True(await Send(SesService(ClosedPort(), resend.Port, ClosedPort(), sesTransport: timeout ? NeverConnects() : null)));
            Assert.Single(resend.Requests);
        }

        [Fact]
        public async Task SesAndResendUnavailable_SentBySmtp2Go()
        {
            using var ses = new FakeServer(false, (503, "{}"));
            using var resend = new FakeServer(false, (503, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(SesService(ses.Port, resend.Port, smtp2Go.Port)));
            Assert.Single(ses.Requests);
            Assert.Single(resend.Requests);
            Assert.Single(smtp2Go.Requests);
        }

        [Theory]
        [InlineData("desactive", true)]
        [InlineData("desactive", false)]
        [InlineData("", true)]
        [InlineData(null, false)]
        public async Task ResendDisabled_Skipped(string? resendKey, bool withSmtp2Go)
        {
            using var ses = new FakeServer(false, (200, SesOk), (503, "{}"));
            using var resend = new FakeServer(false, (200, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            var svc = SesService(ses.Port, resend.Port, smtp2Go.Port, new()
            {
                ["Resend:ApiKey"] = resendKey,
                ["Smtp2Go:ApiKey"] = withSmtp2Go ? "api-test" : null,
            });
            Assert.True(await Send(svc));                 // par SES
            Assert.Equal(withSmtp2Go, await Send(svc));   // SES en panne
            Assert.Equal(2, ses.Requests.Count);
            Assert.Empty(resend.Requests);
            Assert.Equal(withSmtp2Go ? 1 : 0, smtp2Go.Requests.Count);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("false")]
        [InlineData("")]
        [InlineData("oui")]
        public async Task SesNotEnabled_ResendFirst_EvenWithTheDisabledKey(string? enabled)
        {
            using var ses = new FakeServer(false, (200, SesOk));
            using var resend = new FakeServer(false, (401, "{\"name\":\"validation_error\"}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            var svc = SesService(ses.Port, resend.Port, smtp2Go.Port, new() { ["Ses:Enabled"] = enabled, ["Resend:ApiKey"] = "desactive" });
            Assert.False(await Send(svc));
            Assert.Empty(ses.Requests);
            Assert.Equal("Bearer desactive", Assert.Single(resend.Requests).Headers["Authorization"]);
            Assert.Empty(smtp2Go.Requests);
        }

        [Fact]
        public async Task Integration_WithoutRedirect_NothingSentByAnyone()
        {
            using var ses = new FakeServer(false, (200, SesOk));
            using var resend = new FakeServer(false, (200, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            var svc = SesService(ses.Port, resend.Port, smtp2Go.Port, new() { ["WINPLUS_ENV"] = "integration", ["EMAIL_REDIRECT_TO"] = " " });
            Assert.True(await Send(svc));
            Assert.True(await svc.SendPasswordResetAsync("eleve@example.com", "Awa", "jeton"));
            Assert.Empty(ses.Requests);
            Assert.Empty(resend.Requests);
            Assert.Empty(smtp2Go.Requests);
        }

        [Fact]
        public async Task Integration_WithRedirect_OnlyTheRedirectAddressReceives_OnEveryProvider()
        {
            using var ses = new FakeServer(false, (503, "{}"));
            using var resend = new FakeServer(false, (503, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            var svc = SesService(ses.Port, resend.Port, smtp2Go.Port, new() { ["WINPLUS_ENV"] = "integration", ["EMAIL_REDIRECT_TO"] = "boite@winplus.cm" });
            Assert.True(await Send(svc));

            using var doc = JsonDocument.Parse(Assert.Single(ses.Requests).Body);
            var destination = doc.RootElement.GetProperty("Destination");
            Assert.Equal("boite@winplus.cm", Assert.Single(destination.GetProperty("ToAddresses").EnumerateArray()).GetString());
            Assert.Equal("ToAddresses", Assert.Single(destination.EnumerateObject()).Name); // ni copie ni copie cachée
            Assert.Equal("[INTÉGRATION → eleve@example.com] Sujet secret",
                doc.RootElement.GetProperty("Content").GetProperty("Simple").GetProperty("Subject").GetProperty("Data").GetString());
            Assert.Contains("\"to\":[\"boite@winplus.cm\"]", Assert.Single(resend.Requests).Body);
            Assert.Contains("\"to\":[\"boite@winplus.cm\"]", Assert.Single(smtp2Go.Requests).Body);
        }

        [Fact]
        public async Task PlainText_KeepsLinksAndDropsMarkup()
        {
            using var ses = new FakeServer(false, (200, SesOk));
            Assert.True(await SesService(ses.Port, 1, 1).SendPasswordResetAsync("eleve@example.com", "Awa", "jeton-123"));
            using var doc = JsonDocument.Parse(Assert.Single(ses.Requests).Body);
            var text = doc.RootElement.GetProperty("Content").GetProperty("Simple").GetProperty("Body").GetProperty("Text").GetProperty("Data").GetString()!;
            Assert.Contains("Awa", text);
            Assert.Contains("jeton-123", text);
            Assert.Contains("(https://", text);
            Assert.DoesNotContain("<", text);
            Assert.DoesNotContain("font-family", text);
        }
    }
}
