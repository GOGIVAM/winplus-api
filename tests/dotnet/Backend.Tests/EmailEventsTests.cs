using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests
{
    /// <summary>Désabonnement signé, avis de Resend et de SES, adresses bloquées. Vrais services, base en mémoire.</summary>
    public class EmailEventsTests
    {
        private const string Topic = "arn:aws:sns:eu-north-1:123456789012:winplus-avis";
        private static readonly string ResendSecret = "whsec_" + Convert.ToBase64String(Encoding.UTF8.GetBytes("cle-de-test-resend-32-caracteres"));

        private readonly string _name = Guid.NewGuid().ToString();
        private readonly InMemoryDatabaseRoot _root = new();
        private readonly EmailSuppressionService _suppressions;
        private readonly EmailUnsubscribeService _unsubscribe;
        private readonly IConfiguration _configuration;

        public EmailEventsTests()
        {
            var scopes = new ServiceCollection().AddScoped<ApplicationDbContext>(_ => Db()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
            _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JWT:SecretKey"] = "une-cle-de-test-suffisamment-longue", ["Resend:WebhookSecret"] = ResendSecret, ["Ses:TopicArn"] = Topic,
            }).Build();
            _suppressions = new(scopes, NullLogger<EmailSuppressionService>.Instance);
            _unsubscribe = new(scopes, _configuration, NullLogger<EmailUnsubscribeService>.Instance);
            using var db = Db();
            db.Users.Add(new User { Id = 1, Email = "Awa@example.com", Role = "student" });
            db.SaveChanges();
        }

        private TestApplicationDbContext Db() => TestApplicationDbContext.Create(_name, _root);

        private EmailEventsController Controller(string body, params (string, string)[] headers)
        {
            var http = new DefaultHttpContext();
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            foreach (var (k, v) in headers) http.Request.Headers[k] = v;
            return new(_suppressions, _unsubscribe, _configuration, NullLogger<EmailEventsController>.Instance) { ControllerContext = new() { HttpContext = http } };
        }

        // ── Désabonnement ──

        private async Task<string> TokenAsync(NotificationCategory category) =>
            (await _unsubscribe.CreateAsync(" awa@EXAMPLE.com ", category))!.PageUrl.Split("?t=")[1];

        [Theory]
        [InlineData(NotificationCategory.Newsletters, true)]
        [InlineData(NotificationCategory.General, false)]
        [InlineData(NotificationCategory.LearningReminders, false)]
        public async Task Le_lien_coupe_sa_categorie_et_rien_d_autre(NotificationCategory category, bool emailsStillOn)
        {
            using (var db = Db())
            {
                db.UserNotificationSettings.Add(new UserNotificationSettings { UserId = 1, Newsletters = true, Promotions = true });
                db.SaveChanges();
            }
            var token = await TokenAsync(category);
            Assert.IsType<OkObjectResult>(await Controller("").Unsubscribe(token, default));
            Assert.IsType<OkObjectResult>(await Controller("").Unsubscribe(token, default)); // rejouable

            using var after = Db();
            var s = Assert.Single(after.UserNotificationSettings);
            Assert.Equal(emailsStillOn, s.EmailNotifications);
            Assert.Equal(category != NotificationCategory.Newsletters, s.Newsletters);
            Assert.True(s.Promotions);
            Assert.True(s.PushNotifications);
            Assert.True(s.LearningReminders);
        }

        [Fact]
        public async Task Un_jeton_modifie_est_refuse_et_ne_change_rien()
        {
            var token = await TokenAsync(NotificationCategory.Newsletters);
            var parts = token.Split('.');
            foreach (var bad in new[] { null, "", "x", "a.b.c", token + "0", $"{Guid.NewGuid():N}.{parts[1]}.{parts[2]}",
                $"{parts[0]}.General.{parts[2]}", $"{parts[0]}.Transactional.{parts[2]}", $"{parts[0]}.4.{parts[2]}" })
                Assert.IsType<BadRequestObjectResult>(await Controller("").Unsubscribe(bad, default));
            using var db = Db();
            Assert.Empty(db.UserNotificationSettings);
        }

        [Fact]
        public async Task Pas_de_lien_sans_compte_ni_pour_un_email_de_compte_et_jamais_l_adresse_dans_le_lien()
        {
            Assert.Null(await _unsubscribe.CreateAsync("inconnu@example.com", NotificationCategory.Newsletters));
            Assert.Null(await _unsubscribe.CreateAsync("awa@example.com", NotificationCategory.Transactional));
            Assert.DoesNotContain("awa", await TokenAsync(NotificationCategory.Newsletters), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Le_lien_se_place_a_l_endroit_prevu_ou_a_la_fin()
        {
            var links = new UnsubscribeLinks("https://winplus.cm/unsubscribe?t=j", "https://api/u");
            var campaign = AdminEmailCampaignWorker.BuildHtml("x");
            Assert.Contains(links.PageUrl, EmailUnsubscribeService.AddFooterLink(campaign, links));
            Assert.DoesNotContain(EmailUnsubscribeService.Placeholder, EmailUnsubscribeService.AddFooterLink(campaign, null));
            Assert.EndsWith("</p></body></html>", EmailUnsubscribeService.AddFooterLink("<html><body>x</body></html>", links));
            Assert.Equal("x", EmailUnsubscribeService.AddFooterLink("x", null));
        }

        // ── Resend ──

        private async Task<IActionResult> ResendAsync(string body, string? secret = null, int ageMinutes = 0, string? signedBody = null)
        {
            var at = DateTimeOffset.UtcNow.AddMinutes(-ageMinutes).ToUnixTimeSeconds().ToString();
            var key = Convert.FromBase64String((secret ?? ResendSecret)["whsec_".Length..]);
            var signature = Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"msg_1.{at}.{signedBody ?? body}")));
            return await Controller(body, ("svix-id", "msg_1"), ("svix-timestamp", at), ("svix-signature", $"v1,autre v1,{signature}")).Resend(default);
        }

        private static string ResendBody(string type, string? kind = null) => JsonSerializer.Serialize(new
        {
            type, data = new { to = new[] { "Awa@Example.com" }, bounce = new { type = kind ?? "Permanent" } },
        });

        [Theory]
        [InlineData("email.bounced", "Permanent", "bounce")]
        [InlineData("email.complained", null, "complaint")]
        [InlineData("email.bounced", "Transient", null)]
        [InlineData("email.delivered", null, null)]
        public async Task Resend_bloque_les_erreurs_definitives_et_les_plaintes(string type, string? kind, string? reason)
        {
            Assert.IsType<OkResult>(await ResendAsync(ResendBody(type, kind)));
            Assert.IsType<OkResult>(await ResendAsync(ResendBody(type, kind)));
            using var db = Db();
            Assert.Equal(reason == null ? Array.Empty<string>() : new[] { reason }, db.EmailSuppressions.Select(s => s.Reason).ToArray());
            Assert.Equal(reason != null, await _suppressions.IsSuppressedAsync(" AWA@example.com "));
        }

        [Fact]
        public async Task Resend_refuse_une_signature_fausse_ou_ancienne()
        {
            var body = ResendBody("email.complained");
            Assert.IsType<UnauthorizedResult>(await ResendAsync(body, secret: "whsec_" + Convert.ToBase64String(new byte[32])));
            Assert.IsType<UnauthorizedResult>(await ResendAsync(body, ageMinutes: 6));
            Assert.IsType<UnauthorizedResult>(await ResendAsync(body, signedBody: "{}"));
            Assert.IsType<UnauthorizedResult>(await Controller(body).Resend(default));
            Assert.False(ResendWebhook.IsValid(null, "a", "1", "v1,x", body, DateTimeOffset.FromUnixTimeSeconds(1)));
            Assert.False(await _suppressions.IsSuppressedAsync("awa@example.com"));
        }

        [Fact]
        public async Task Un_avis_signe_mais_illisible_est_accepte_sans_effet() =>
            Assert.IsType<OkResult>(await ResendAsync("{\"type\":\"email.bounced\"}"));

        [Fact]
        public async Task Une_plainte_prime_sur_une_erreur_et_jamais_l_inverse()
        {
            await _suppressions.SuppressAsync(new[] { "a@b.c" }, "bounce", "resend");
            await _suppressions.SuppressAsync(new[] { "A@b.c" }, "complaint", "ses");
            await _suppressions.SuppressAsync(new[] { "a@b.c", "" }, "bounce", "ses");
            using var db = Db();
            Assert.Equal("complaint", Assert.Single(db.EmailSuppressions).Reason);
        }

        // ── SES par SNS ──

        private sealed class FakeAmazon : HttpMessageHandler
        {
            public readonly RSA Key = RSA.Create(2048);
            public readonly List<Uri> Calls = new();
            private readonly string _pem;
            public FakeAmazon() => _pem = new CertificateRequest("CN=sns.amazonaws.com", Key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)).ExportCertificatePem();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Calls.Add(request.RequestUri!);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_pem) });
            }
        }

        private readonly FakeAmazon _amazon = new();

        private async Task<IActionResult> SesAsync(string message, string version = "2", Action<Dictionary<string, string>>? tamper = null, string type = "Notification")
        {
            var m = new Dictionary<string, string> { ["Message"] = message, ["MessageId"] = "1", ["Timestamp"] = "t", ["TopicArn"] = Topic, ["Type"] = type };
            if (type != "Notification") (m["SubscribeURL"], m["Token"]) = ("https://sns.eu-north-1.amazonaws.com/?Action=ConfirmSubscription", "k");
            var text = string.Concat(m.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}\n{p.Value}\n"));
            m["Signature"] = Convert.ToBase64String(_amazon.Key.SignData(Encoding.UTF8.GetBytes(text),
                version == "2" ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1, RSASignaturePadding.Pkcs1));
            m["SignatureVersion"] = version;
            m["SigningCertURL"] = "https://sns.eu-north-1.amazonaws.com/SimpleNotificationService-1.pem";
            tamper?.Invoke(m);
            return await Controller(JsonSerializer.Serialize(m)).Ses(new SnsMessageVerifier(new HttpClient(_amazon)), default);
        }

        private const string SesBounce = "{\"eventType\":\"Bounce\",\"bounce\":{\"bounceType\":\"Permanent\",\"bouncedRecipients\":[{\"emailAddress\":\"awa@example.com\"}]}}";

        [Theory]
        [InlineData(SesBounce, "1", true)]
        [InlineData(SesBounce, "2", true)]
        [InlineData("{\"notificationType\":\"Complaint\",\"complaint\":{\"complainedRecipients\":[{\"emailAddress\":\"awa@example.com\"}]}}", "2", true)]
        [InlineData("{\"eventType\":\"Bounce\",\"bounce\":{\"bounceType\":\"Transient\",\"bouncedRecipients\":[{\"emailAddress\":\"awa@example.com\"}]}}", "2", false)]
        [InlineData("{\"eventType\":\"Delivery\"}", "2", false)]
        public async Task Ses_bloque_les_erreurs_definitives_et_les_plaintes(string message, string version, bool blocked)
        {
            Assert.IsType<OkResult>(await SesAsync(message, version));
            Assert.Equal(blocked, await _suppressions.IsSuppressedAsync("awa@example.com"));
        }

        [Fact]
        public async Task Ses_refuse_un_message_modifie_un_autre_sujet_ou_un_certificat_d_ailleurs()
        {
            Assert.IsType<UnauthorizedResult>(await SesAsync(SesBounce, tamper: m => m["Message"] = SesBounce.Replace("awa", "bob")));
            _amazon.Calls.Clear();
            Assert.IsType<UnauthorizedResult>(await SesAsync(SesBounce, tamper: m => m["TopicArn"] = Topic + "x"));
            foreach (var url in new[] { "https://sns.eu-north-1.amazonaws.com.pirate.cm/a.pem", "http://sns.eu-north-1.amazonaws.com/a.pem",
                "https://pirate.cm/sns.eu-north-1.amazonaws.com/a.pem", "https://sns.eu-north-1.amazonaws.com:8443/a.pem", "file:///etc/passwd", "" })
                Assert.IsType<UnauthorizedResult>(await SesAsync(SesBounce, tamper: m => m["SigningCertURL"] = url));
            Assert.Empty(_amazon.Calls); // aucun appel vers une adresse douteuse
            Assert.False(await _suppressions.IsSuppressedAsync("awa@example.com"));
        }

        [Fact]
        public async Task Ses_confirme_l_abonnement_du_bon_sujet()
        {
            Assert.IsType<OkResult>(await SesAsync("confirmez", type: "SubscriptionConfirmation"));
            Assert.Contains(_amazon.Calls, u => u.Query == "?Action=ConfirmSubscription");
        }
    }
}
