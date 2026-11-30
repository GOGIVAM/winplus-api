using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Backend.Middlewares;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit du 30/11 : en-têtes de sécurité HTTP absents des réponses de l'API.
    /// </summary>
    public class SecurityHeadersMiddlewareTests
    {
        /// <summary>Réponse de test qui garde les rappels OnStarting pour les jouer au « départ » de la réponse.</summary>
        private sealed class StartableResponse : HttpResponseFeature
        {
            private readonly List<(Func<object, Task> Cb, object State)> _starting = new();
            public override void OnStarting(Func<object, Task> callback, object state) => _starting.Add((callback, state));
            public async Task StartAsync()
            {
                for (var i = _starting.Count - 1; i >= 0; i--) await _starting[i].Cb(_starting[i].State);
            }
        }

        private static async Task<HttpResponse> Run(RequestDelegate action)
        {
            var feature = new StartableResponse { Body = new MemoryStream() };
            var ctx = new DefaultHttpContext();
            ctx.Features.Set<IHttpResponseFeature>(feature);
            await new SecurityHeadersMiddleware(action).InvokeAsync(ctx);
            await feature.StartAsync();
            return ctx.Response;
        }

        [Fact]
        public async Task ToutesLesReponses_PortentLesEnTetesDeSecurite()
        {
            var res = await Run(c => { c.Response.StatusCode = 200; return Task.CompletedTask; });

            Assert.Equal("nosniff", res.Headers["X-Content-Type-Options"]);
            Assert.Equal("DENY", res.Headers["X-Frame-Options"]);
            Assert.Equal("no-referrer", res.Headers["Referrer-Policy"]);
            Assert.Equal("max-age=31536000", res.Headers["Strict-Transport-Security"]);
            Assert.False(res.Headers.ContainsKey("Content-Security-Policy")); // API JSON : pas de CSP
        }

        [Fact]
        public async Task ReponseViderParUneErreur_GardeLesEnTetes()
        {
            // Un gestionnaire d'erreurs qui vide les en-têtes avant d'écrire la réponse ne les fait pas disparaître.
            var res = await Run(c => { c.Response.Headers.Clear(); c.Response.StatusCode = 500; return Task.CompletedTask; });
            Assert.Equal("nosniff", res.Headers["X-Content-Type-Options"]);
            Assert.Equal("DENY", res.Headers["X-Frame-Options"]);
        }

        [Fact]
        public async Task EnTeteDejaChoisiParUneAction_NestPasEcrase()
        {
            var res = await Run(c => { c.Response.Headers["Referrer-Policy"] = "same-origin"; return Task.CompletedTask; });
            Assert.Equal("same-origin", res.Headers["Referrer-Policy"]);
        }
    }
}
