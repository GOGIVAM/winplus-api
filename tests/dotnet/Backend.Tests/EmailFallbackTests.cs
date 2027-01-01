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
    /// Envoi par Resend seul, et outillage commun avec EmailSesTests. Les fournisseurs
    /// sont de faux serveurs HTTP sur 127.0.0.1 : rien ne sort du poste.
    /// </summary>
    public partial class EmailFallbackTests
    {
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

        private EmailService Service(int resendPort)
        {
            var factory = new Mock<IHttpClientFactory>(MockBehavior.Strict);
            factory.Setup(f => f.CreateClient("ResendClient")).Returns(() => ResendClient(resendPort));
            return new EmailService(factory.Object, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Resend:ApiKey"] = "re_test" }).Build(),
                _log, new Mock<INotificationPreferenceService>().Object);
        }

        private static HttpClient ResendClient(int port, HttpMessageHandler? transport = null)
            => new(new ToLocal("api.resend.com", port, transport ?? new SocketsHttpHandler { UseProxy = false })) { Timeout = TimeSpan.FromSeconds(2) };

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

        [Theory]
        [InlineData(200, true)]
        [InlineData(500, false)]
        [InlineData(429, false)]
        [InlineData(0, false)] // sans réponse
        public async Task WithoutSes_OneResendAttemptOnly(int status, bool expected)
        {
            using var resend = new FakeServer(true, status == 0 ? null : (status, "{}"));
            Assert.Equal(expected, await Send(Service(resend.Port), "parent@example.org"));
            var sent = Assert.Single(resend.Requests);
            Assert.Equal("/emails", sent.Path);
            Assert.Equal("Bearer re_test", sent.Headers["Authorization"]);
            Assert.Equal("application/json; charset=utf-8", sent.Headers["Content-Type"]);
            Assert.False(sent.Headers.ContainsKey("Idempotency-Key"));
            using var doc = JsonDocument.Parse(sent.Body);
            Assert.Equal(new[] { "from", "to", "subject", "html", "reply_to" }, doc.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal("parent@example.org", doc.RootElement.GetProperty("reply_to")[0].GetString());
        }

        private void AssertLogsArePrivate()
        {
            Assert.NotEmpty(_log.Lines);
            foreach (var secret in new[] { "eleve@", "parent@", "secret", "re_test", "AKIATEST", "cle-aws-test" })
                Assert.DoesNotContain(_log.Lines, l => l.Contains(secret));
        }
    }
}
