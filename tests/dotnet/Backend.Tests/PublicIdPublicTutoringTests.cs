using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Plan UUID, lot 3a (tutorat public, forum, avis). Fiches tuteur : l'entier reste le COMPTE du tuteur, l'uuid
    /// est celui du PROFIL tuteur ; les deux mènent au même compte. Forum et avis : uuid ou entier, même chemin.
    /// </summary>
    public class PublicIdPublicTutoringTests
    {
        private const int TuteurCompte = 50;

        private static TestApplicationDbContext Seed()
        {
            var db = TestApplicationDbContext.Create($"pid3a-{Guid.NewGuid()}");
            db.TutorProfiles.Add(new TutorProfile { Id = 7, UserId = TuteurCompte });
            db.ForumThreads.Add(new ForumThread { Id = 30, UserId = 1, Title = "Question", Content = "...", Category = "maths" });
            db.SaveChanges();
            return db;
        }

        private static ControllerContext Ctx(ApplicationDbContext db) => new()
        {
            HttpContext = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(db).BuildServiceProvider() },
        };

        [Fact]
        public async Task AvisDUnTuteur_ParUuidDuProfil_MemeCompteQueParEntier()
        {
            using var db = Seed();
            var service = new Mock<ITutorReviewService>();
            service.Setup(s => s.GetForTutorAsync(TuteurCompte, 1, 20)).ReturnsAsync(new List<TutorReviewDto>());
            var ctl = new TutorReviewController(service.Object) { ControllerContext = Ctx(db) };

            Assert.IsType<OkObjectResult>((await ctl.GetForTutor(TuteurCompte.ToString())).Result);
            Assert.IsType<OkObjectResult>((await ctl.GetForTutor(db.TutorProfiles.Single().PublicId.ToString())).Result);
            service.Verify(s => s.GetForTutorAsync(TuteurCompte, 1, 20), Times.Exactly(2));
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task AvisDUnTuteur_ReferenceInvalideOuInconnue_404SansAppel(string reference)
        {
            using var db = Seed();
            var service = new Mock<ITutorReviewService>(MockBehavior.Strict);
            var ctl = new TutorReviewController(service.Object) { ControllerContext = Ctx(db) };
            Assert.IsType<NotFoundResult>((await ctl.GetForTutor(reference)).Result);
        }

        [Fact]
        public async Task FilDuForum_ParUuid_MemeIdentifiantEntierAuService()
        {
            using var db = Seed();
            var forum = new Mock<IForumService>();
            forum.Setup(s => s.GetThreadByIdAsync(30)).ReturnsAsync(new ForumThreadResponse { Id = 30 });
            var ctl = new ForumController(forum.Object, Mock.Of<INtfyService>(), NullLogger<ForumController>.Instance,
                Mock.Of<IHttpClientFactory>(), Mock.Of<IServiceScopeFactory>()) { ControllerContext = Ctx(db) };

            Assert.IsType<OkObjectResult>(await ctl.GetThread("30"));
            Assert.IsType<OkObjectResult>(await ctl.GetThread(db.ForumThreads.Single().PublicId.ToString()));
            Assert.IsType<NotFoundResult>(await ctl.GetThread(Guid.NewGuid().ToString()));
            forum.Verify(s => s.GetThreadByIdAsync(30), Times.Exactly(2));
        }

        [Theory]
        [InlineData("Jean-Éloi", "N'Diaye", "jean-eloi-n-diaye")]
        [InlineData("", "", "tuteur")]
        [InlineData(null, null, "tuteur")]
        public void LibelleDAdresse_TireDuNomAffiche(string? prenom, string? nom, string attendu) =>
            Assert.Equal(attendu, TutorProfileService.TutorSlug(prenom, nom));

        [Fact]
        public void MigrationSql_DoteLesQuatreTables()
        {
            string? path = null;
            for (var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = System.IO.Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_3a_TutoratPublic.sql");
                if (System.IO.File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            var sql = System.IO.File.ReadAllText(path!);
            foreach (var t in new[] { "ForumThreads", "ForumPosts", "Reviews", "TutorReviews" })
                Assert.Contains($"SELECT winplus_ensure_public_id('{t}');", sql);
        }
    }
}
