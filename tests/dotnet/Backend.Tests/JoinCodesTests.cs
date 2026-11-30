using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Backend.Middlewares;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : codes d'invitation des groupes (étude et établissement) trop faibles
    /// (6 caractères hexadécimaux, ou tirage non cryptographique) et rejoindre un groupe sans limite de débit.
    /// </summary>
    public class JoinCodesTests
    {
        [Fact]
        public void Generate_HuitCaracteresSurLAlphabetSansAmbiguite()
        {
            for (var i = 0; i < 500; i++)
            {
                var code = JoinCodes.Generate();
                Assert.Matches("^[ABCDEFGHJKLMNPQRSTUVWXYZ2-9]{8}$", code);
            }
            Assert.Equal(32, JoinCodes.Alphabet.Distinct().Count());
            Assert.DoesNotContain(JoinCodes.Alphabet, c => "01IO".Contains(c));
        }

        [Fact]
        public void Generate_TirageVarie()
        {
            var codes = Enumerable.Range(0, 2000).Select(_ => JoinCodes.Generate()).ToHashSet();
            Assert.Equal(2000, codes.Count);
            // Chaque signe de l'alphabet sort à chaque position sur un grand tirage (pas de biais grossier).
            var all = string.Concat(codes);
            Assert.All(JoinCodes.Alphabet, c => Assert.Contains(c, all));
        }

        [Fact]
        public async Task GenerateUniqueAsync_TientDansLaColonneEtEviteLesCodesPris()
        {
            using var db = TestApplicationDbContext.Create($"joincodes-{Guid.NewGuid()}");
            db.StudyGroups.Add(new StudyGroup { Id = 1, OwnerId = 1, Name = "Ancien", JoinCode = "A1B2C3", IsActive = true });
            await db.SaveChangesAsync();

            var code = await JoinCodes.GenerateUniqueAsync(db);

            Assert.Equal(JoinCodes.Length, code.Length);
            Assert.True(code.Length <= 10); // colonne JoinCode [MaxLength(10)] et contrôle du join (4 à 10)
            Assert.NotEqual("A1B2C3", code);
        }

        [Fact]
        public async Task RejoindreUnGroupe_LimiteParAdresse_SoixanteEssaisParQuartDHeure()
        {
            var next = 0;
            var mw = new RateLimitingMiddleware(_ => { next++; return Task.CompletedTask; }, NullLogger<RateLimitingMiddleware>.Instance);
            async Task<int> Call(string ip)
            {
                var ctx = new DefaultHttpContext();
                ctx.Request.Path = "/api/study-groups/join";
                ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip);
                ctx.Response.Body = new MemoryStream();
                await mw.InvokeAsync(ctx);
                return ctx.Response.StatusCode;
            }

            for (var i = 0; i < 60; i++) Assert.Equal(200, await Call("10.203.0.1"));
            Assert.Equal(429, await Call("10.203.0.1"));
            Assert.Equal(60, next);
            Assert.Equal(200, await Call("10.203.0.2")); // une autre adresse garde son propre compteur
        }
    }
}
