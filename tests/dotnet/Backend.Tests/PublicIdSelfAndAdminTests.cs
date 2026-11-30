using System;
using System.Collections.Generic;
using System.Linq;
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
    /// Plan UUID, lot 2b-2 (C+D) : routes « soi-même ou ayant droit » et routes d'administration par utilisateur ;
    /// l'uuid est accepté en plus de l'entier, le contrôle d'accès de l'action est inchangé.
    /// </summary>
    public class PublicIdSelfAndAdminTests
    {
        private const int Eleve = 1, Autre = 2;

        private static TestApplicationDbContext Seed()
        {
            var db = TestApplicationDbContext.Create($"pidself-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = Eleve, Email = "e@t.l", Role = "student" },
                new User { Id = Autre, Email = "a@t.l", Role = "student" });
            db.SaveChanges();
            return db;
        }

        private static string Uuid(ApplicationDbContext db, int id) => db.Users.Single(u => u.Id == id).PublicId.ToString();

        private static EnrollmentsController Enrollments(ApplicationDbContext db, int caller, string role)
        {
            var svc = new Mock<IEnrollmentService>();
            svc.Setup(s => s.GetUserEnrollmentsAsync(It.IsAny<int>())).ReturnsAsync(new List<Enrollment>());
            return new EnrollmentsController(svc.Object, Mock.Of<ISubjectService>(), Mock.Of<IContentAccessService>(), NullLogger<EnrollmentsController>.Instance)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        RequestServices = new ServiceCollection().AddSingleton<ApplicationDbContext>(db).BuildServiceProvider(),
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("user_id", caller.ToString()), new Claim("role", role), new Claim(ClaimTypes.Role, role),
                        }, "test")),
                    },
                },
            };
        }

        private static int Status(IActionResult r) => r switch { ObjectResult o => o.StatusCode ?? 200, StatusCodeResult s => s.StatusCode, _ => 200 };

        [Fact]
        public async Task SesPropresInscriptions_ParUuidCommeParEntier()
        {
            using var db = Seed();
            Assert.IsType<OkObjectResult>(await Enrollments(db, Eleve, "student").GetUserEnrollments(Eleve.ToString()));
            Assert.IsType<OkObjectResult>(await Enrollments(db, Eleve, "student").GetUserEnrollments(Uuid(db, Eleve)));
        }

        [Fact]
        public async Task InscriptionsDAutrui_MemeRefusParUuidQueParEntier()
        {
            using var db = Seed();
            var parEntier = Status(await Enrollments(db, Eleve, "student").GetUserEnrollments(Autre.ToString()));
            var parUuid = Status(await Enrollments(db, Eleve, "student").GetUserEnrollments(Uuid(db, Autre)));
            Assert.Equal(403, parEntier);
            Assert.Equal(parEntier, parUuid);
        }

        [Fact]
        public async Task Administration_InscriptionsDUnUtilisateur_ParUuid()
        {
            using var db = Seed();
            Assert.IsType<OkObjectResult>(await Enrollments(db, 99, "admin").GetUserEnrollments(Uuid(db, Autre)));
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task ReferenceInvalideOuInconnue_404(string reference)
        {
            using var db = Seed();
            Assert.IsType<NotFoundResult>(await Enrollments(db, Eleve, "student").GetUserEnrollments(reference));
        }
    }
}
