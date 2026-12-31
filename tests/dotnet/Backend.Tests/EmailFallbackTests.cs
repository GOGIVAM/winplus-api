using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Backend.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Secours SMTP2GO de Resend. Les deux fournisseurs sont de faux serveurs HTTP
    /// sur 127.0.0.1 : les vraies adresses sont réécrites, rien ne sort du poste.
    /// </summary>
    public partial class EmailFallbackTests
    {
        private const string Smtp2GoOk = "{\"request_id\":\"r\",\"data\":{\"succeeded\":1,\"failed\":0,\"failures\":[],\"email_id\":\"x\"}}";

        private sealed record Received(string Path, Dictionary<string, string> Headers, string Body);

        /// <summary>Faux serveur : une réponse par requête (la dernière se répète) ; null = lit la requête et ne répond pas.</summary>
        private sealed class FakeServer : IDisposable
        {
            private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
            private readonly (int Status, string Body)?[] _replies;
            private readonly bool _cutInsteadOfHanging;
            private readonly List<TcpClient> _hanging = new();
            public readonly List<Received> Requests = new();
            public int Port { get; }
            /// <summary>En-tête x-amzn-ErrorType des erreurs AWS.</summary>
            public string? AmznErrorType { get; init; }

            public FakeServer(bool cut, params (int, string)?[] replies)
            {
                _cutInsteadOfHanging = cut;
                _replies = replies;
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(LoopAsync);
            }

            private async Task LoopAsync()
            {
                try { while (true) await HandleAsync(await _listener.AcceptTcpClientAsync()); }
                catch (Exception) { /* serveur arrêté */ }
            }

            private async Task HandleAsync(TcpClient client)
            {
                var stream = client.GetStream();
                var raw = new List<byte>();
                var buffer = new byte[65536];
                int end;
                while ((end = Encoding.Latin1.GetString(raw.ToArray()).IndexOf("\r\n\r\n", StringComparison.Ordinal)) < 0)
                {
                    var read = await stream.ReadAsync(buffer);
                    if (read == 0) return;
                    raw.AddRange(buffer.Take(read));
                }
                var lines = Encoding.Latin1.GetString(raw.ToArray(), 0, end).Split("\r\n");
                var headers = lines.Skip(1).Select(l => l.Split(": ", 2)).ToDictionary(h => h[0], h => h[1], StringComparer.OrdinalIgnoreCase);
                var length = int.Parse(headers["Content-Length"]);
                while (raw.Count < end + 4 + length)
                    raw.AddRange(buffer.Take(await stream.ReadAsync(buffer)));

                (int Status, string Body)? reply;
                lock (Requests)
                {
                    reply = _replies[Math.Min(Requests.Count, _replies.Length - 1)];
                    Requests.Add(new(lines[0].Split(' ')[1], headers, Encoding.UTF8.GetString(raw.ToArray(), end + 4, length)));
                }
                if (reply is null)
                {
                    if (_cutInsteadOfHanging) client.Dispose(); else _hanging.Add(client);
                    return;
                }
                var body = Encoding.UTF8.GetBytes(reply.Value.Body);
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {reply.Value.Status} X\r\n{(AmznErrorType == null ? "" : $"x-amzn-ErrorType: {AmznErrorType}\r\n")}Content-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                await stream.WriteAsync(body);
                client.Dispose();
            }

            public void Dispose()
            {
                _listener.Stop();
                _hanging.ForEach(c => c.Dispose());
            }
        }

        /// <summary>Envoie vers le faux serveur ce qui était destiné au fournisseur ; tout autre hôte est une erreur.</summary>
        private sealed class ToLocal : DelegatingHandler
        {
            private readonly string _expectedHost;
            private readonly int _port;
            public ToLocal(string expectedHost, int port, HttpMessageHandler inner) : base(inner) => (_expectedHost, _port) = (expectedHost, port);
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Assert.Equal(_expectedHost, request.RequestUri!.Host);
                request.RequestUri = new Uri($"http://127.0.0.1:{_port}{request.RequestUri.AbsolutePath}");
                return base.SendAsync(request, ct);
            }
        }

        private sealed class ListLogger : ILogger<EmailService>
        {
            public readonly List<string> Lines = new();
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
                => Lines.Add(format(state, ex) + ex);
        }

        private readonly ListLogger _log = new();

        private EmailService Service(int resendPort, int smtp2GoPort, bool withFallback = true, HttpMessageHandler? resendTransport = null)
        {
            HttpClient Client(string host, int port, HttpMessageHandler? transport = null)
                => new(new ToLocal(host, port, transport ?? new SocketsHttpHandler { UseProxy = false })) { Timeout = TimeSpan.FromSeconds(2) };

            var factory = new Mock<IHttpClientFactory>(MockBehavior.Strict);
            factory.Setup(f => f.CreateClient("ResendClient")).Returns(() => Client("api.resend.com", resendPort, resendTransport));
            if (withFallback)
                factory.Setup(f => f.CreateClient("Smtp2GoClient")).Returns(() => Client("api.smtp2go.com", smtp2GoPort));

            var settings = new Dictionary<string, string?> { ["Resend:ApiKey"] = "re_test" };
            if (withFallback) settings["Smtp2Go:ApiKey"] = "api-test";
            return new EmailService(factory.Object, new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
                _log, new Mock<INotificationPreferenceService>().Object);
        }

        private static Task<bool> Send(EmailService svc, string? replyTo = null)
            => svc.SendGenericEmailAsync("eleve@example.com", "Sujet secret", "<p>Contenu secret é</p>", NotificationCategory.Transactional, replyTo);

        private static int ClosedPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        [Fact]
        public async Task ResendAccepts_Smtp2GoNotCalled()
        {
            using var resend = new FakeServer(false, (200, "{\"id\":\"1\"}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(Service(resend.Port, smtp2Go.Port)));
            Assert.Single(resend.Requests);
            Assert.Empty(smtp2Go.Requests);
        }

        [Theory]
        [InlineData(500, "application_error")]
        [InlineData(502, null)]
        [InlineData(503, "service_unavailable")]
        [InlineData(429, "rate_limit_exceeded")]
        [InlineData(429, "daily_quota_exceeded")]
        [InlineData(403, "monthly_quota_exceeded")]
        public async Task ResendUnavailableOrOverQuota_SentOnceBySmtp2Go(int status, string? name)
        {
            using var resend = new FakeServer(false, (status, name == null ? "<html>panne</html>" : $"{{\"name\":\"{name}\"}}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(Service(resend.Port, smtp2Go.Port), "parent@example.org"));
            Assert.Single(resend.Requests);

            var sent = Assert.Single(smtp2Go.Requests);
            Assert.Equal("/v3/email/send", sent.Path);
            Assert.Equal("api-test", sent.Headers["X-Smtp2go-Api-Key"]);
            Assert.False(sent.Headers.ContainsKey("Authorization")); // la clé Resend ne part pas chez SMTP2GO
            using var doc = JsonDocument.Parse(sent.Body);
            var root = doc.RootElement;
            Assert.Equal("WinPlus <support@winplus.cm>", root.GetProperty("sender").GetString());
            Assert.Equal("eleve@example.com", Assert.Single(root.GetProperty("to").EnumerateArray()).GetString());
            Assert.Equal("Sujet secret", root.GetProperty("subject").GetString());
            Assert.Equal("<p>Contenu secret é</p>", root.GetProperty("html_body").GetString());
            var header = Assert.Single(root.GetProperty("custom_headers").EnumerateArray());
            Assert.Equal("Reply-To", header.GetProperty("header").GetString());
            Assert.Equal("parent@example.org", header.GetProperty("value").GetString());
        }

        [Fact]
        public async Task ConnectionRefused_SentBySmtp2Go()
        {
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(Service(ClosedPort(), smtp2Go.Port)));
            Assert.Single(smtp2Go.Requests);
        }

        [Fact]
        public async Task TimeoutWhileConnecting_NothingSentToResend_SentBySmtp2Go()
        {
            var neverConnects = new SocketsHttpHandler
            {
                UseProxy = false,
                ConnectCallback = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); },
            };
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(Service(1, smtp2Go.Port, resendTransport: neverConnects)));
            Assert.Single(smtp2Go.Requests);
        }

        [Theory]
        [InlineData(400, "validation_error")]
        [InlineData(401, "validation_error")]
        [InlineData(403, "validation_error")]
        [InlineData(422, "missing_required_field")]
        public async Task ResendRejects_NoFallback(int status, string name)
        {
            using var resend = new FakeServer(false, (status, $"{{\"name\":\"{name}\",\"message\":\"eleve@example.com\"}}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.False(await Send(Service(resend.Port, smtp2Go.Port)));
            Assert.Single(resend.Requests);
            Assert.Empty(smtp2Go.Requests);
        }

        [Theory]
        [InlineData(false)] // délai dépassé
        [InlineData(true)]  // connexion coupée
        public async Task NoAnswerAfterSending_ReplayedOnResendWithTheSameKey(bool cut)
        {
            using var resend = new FakeServer(cut, null, (200, "{\"id\":\"1\"}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(Service(resend.Port, smtp2Go.Port)));
            Assert.Equal(2, resend.Requests.Count);
            Assert.False(string.IsNullOrWhiteSpace(resend.Requests[0].Headers["Idempotency-Key"]));
            Assert.Equal(resend.Requests[0].Headers["Idempotency-Key"], resend.Requests[1].Headers["Idempotency-Key"]);
            Assert.Equal(resend.Requests[0].Body, resend.Requests[1].Body);
            Assert.Empty(smtp2Go.Requests);
        }

        [Theory]
        [InlineData(0)] // toujours sans réponse
        [InlineData(409)]
        [InlineData(500)]
        [InlineData(429)]
        public async Task NoAnswerThenReplayFails_NeverSentBySmtp2Go(int replayStatus)
        {
            using var resend = new FakeServer(true, null, replayStatus == 0 ? null : (replayStatus, "{}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.False(await Send(Service(resend.Port, smtp2Go.Port)));
            Assert.Equal(2, resend.Requests.Count);
            Assert.Empty(smtp2Go.Requests);
        }

        [Fact]
        public async Task EachEmailHasItsOwnIdempotencyKey()
        {
            using var resend = new FakeServer(false, (200, "{}"));
            var svc = Service(resend.Port, ClosedPort());
            await Send(svc);
            await Send(svc);
            Assert.NotEqual(resend.Requests[0].Headers["Idempotency-Key"], resend.Requests[1].Headers["Idempotency-Key"]);
        }

        [Theory]
        [InlineData(200, "{\"data\":{\"succeeded\":0,\"failed\":1,\"failures\":[\"eleve@example.com\"]}}")]
        [InlineData(200, "pas du json")]
        [InlineData(401, "{\"data\":{\"error_code\":\"E_ApiResponseCodes.X\",\"error\":\"eleve@example.com\"}}")]
        [InlineData(500, "")]
        public async Task Smtp2GoFails_ReturnsFalse_AfterOneAttempt(int status, string body)
        {
            using var resend = new FakeServer(false, (500, "{}"));
            using var smtp2Go = new FakeServer(false, (status, body));
            Assert.False(await Send(Service(resend.Port, smtp2Go.Port)));
            Assert.Single(smtp2Go.Requests);
            AssertLogsArePrivate();
        }

        [Theory]
        [InlineData(200, true)]
        [InlineData(500, false)]
        [InlineData(429, false)]
        [InlineData(0, false)] // sans réponse
        public async Task WithoutSmtp2GoKey_OneResendAttemptOnly(int status, bool expected)
        {
            using var resend = new FakeServer(true, status == 0 ? null : (status, "{}"));
            Assert.Equal(expected, await Send(Service(resend.Port, 1, withFallback: false), "parent@example.org"));
            var sent = Assert.Single(resend.Requests);
            Assert.Equal("/emails", sent.Path);
            Assert.Equal("Bearer re_test", sent.Headers["Authorization"]);
            Assert.Equal("application/json; charset=utf-8", sent.Headers["Content-Type"]);
            Assert.False(sent.Headers.ContainsKey("Idempotency-Key"));
            using var doc = JsonDocument.Parse(sent.Body);
            Assert.Equal(new[] { "from", "to", "subject", "html", "reply_to" }, doc.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal("parent@example.org", doc.RootElement.GetProperty("reply_to")[0].GetString());
        }

        [Fact]
        public async Task LogsNeverContainAddressSubjectContentOrKeys()
        {
            using var resend = new FakeServer(false, (503, "{\"name\":\"eleve@example.com\",\"message\":\"Contenu secret\"}"));
            using var smtp2Go = new FakeServer(false, (200, Smtp2GoOk));
            Assert.True(await Send(Service(resend.Port, smtp2Go.Port), "parent@example.org"));
            Assert.Contains(_log.Lines, l => l.Contains("e***@example.com"));
            AssertLogsArePrivate();
        }

        private void AssertLogsArePrivate()
        {
            Assert.NotEmpty(_log.Lines);
            foreach (var secret in new[] { "eleve@", "parent@", "secret", "re_test", "api-test", "AKIATEST", "cle-aws-test" })
                Assert.DoesNotContain(_log.Lines, l => l.Contains(secret));
        }
    }
}
