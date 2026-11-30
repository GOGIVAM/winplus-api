using System;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Data;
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
    /// Plan UUID, lot 2b-2 (A+B, relations parent ou professeur -> élève) : l'uuid de l'enfant est accepté EN PLUS de
    /// l'entier, et le contrôle de lien s'applique exactement comme avant (enfant non lié : même refus qu'avec l'entier).
    /// </summary>
    public class PublicIdRelationsTests
    {
        private const int Parent = 1, Enfant = 2, Inconnu = 3;

        private static TestApplicationDbContext Seed()
        {
            var db = TestApplicationDbContext.Create($"pidrel-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = Parent, Email = "p@t.l", Role = "parent" },
                new User { Id = Enfant, Email = "e@t.l", Role = "student" },
                new User { Id = Inconnu, Email = "x@t.l", Role = "student" });
            db.ParentStudentLinks.Add(new ParentStudentLink { Id = 1, ParentId = Parent, StudentId = Enfant, Status = "accepted" });
            db.SaveChanges();
            return db;
        }

        private static HttpContext Http(ApplicationDbContext db, int userId, string role) => new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(db).AddSingleton<ApplicationDbContext>(db).BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("user_id", userId.ToString()), new Claim("role", role), new Claim(ClaimTypes.Role, role),
            }, "test")),
        };

        private static string Uuid(ApplicationDbContext db, int id) => db.Users.Single(u => u.Id == id).PublicId.ToString();

        // ── A : parent -> enfant ─────────────────────────────────────────────

        private static ParentController Parents(ApplicationDbContext db) =>
            new(Mock.Of<IParentService>(), NullLogger<ParentController>.Instance, db, Mock.Of<IHttpClientFactory>())
            { ControllerContext = new ControllerContext { HttpContext = Http(db, Parent, "parent") } };

        [Fact]
        public async Task Parent_EnfantLie_ParUuidCommeParEntier()
        {
            using var db = Seed();
            Assert.IsType<OkObjectResult>(await Parents(db).GetChildStats(Enfant.ToString()));
            Assert.IsType<OkObjectResult>(await Parents(db).GetChildStats(Uuid(db, Enfant)));
        }

        [Fact]
        public async Task Parent_EnfantNonLie_MemeRefusParUuidQueParEntier()
        {
            using var db = Seed();
            Assert.IsType<ForbidResult>(await Parents(db).GetChildStats(Inconnu.ToString()));
            Assert.IsType<ForbidResult>(await Parents(db).GetChildStats(Uuid(db, Inconnu)));
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task Parent_ReferenceInvalideOuInconnue_404(string reference)
        {
            using var db = Seed();
            Assert.IsType<NotFoundResult>(await Parents(db).GetChildStats(reference));
        }

        // ── B : parent ou professeur -> élève (dossier scolaire) ─────────────

        private static AcademicRecordsController Records(ApplicationDbContext db) =>
            new(db) { ControllerContext = new ControllerContext { HttpContext = Http(db, Parent, "parent") } };

        [Fact]
        public async Task DossierScolaire_EleveLie_ParUuid_EtNonLie_Refuse()
        {
            using var db = Seed();
            Assert.IsType<OkObjectResult>(await Records(db).GetForStudent(Uuid(db, Enfant)));
            Assert.IsType<ForbidResult>(await Records(db).GetForStudent(Uuid(db, Inconnu)));
            Assert.IsType<ForbidResult>(await Records(db).GetForStudent(Inconnu.ToString()));
        }

        // ── Résolution : un compte supprimé se résout comme l'entier (aucun filtre) ──

        [Fact]
        public async Task Resolution_CompteSupprime_RenduCommeLEntier()
        {
            using var db = Seed();
            var u = db.Users.Single(x => x.Id == Inconnu);
            u.IsDeleted = true;
            db.SaveChanges();
            var http = Http(db, Parent, "parent");
            Assert.Equal(Inconnu, await Backend.Utils.EntityRefHttpExtensions.ResolveUserRefAsync(http, u.PublicId.ToString()));
            Assert.Equal(Inconnu, await Backend.Utils.EntityRefHttpExtensions.ResolveUserRefAsync(http, Inconnu.ToString()));
            Assert.Null(await Backend.Utils.EntityRefHttpExtensions.ResolveUserRefAsync(http, "abc"));
        }
    }
}
