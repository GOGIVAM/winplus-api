using System;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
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
    /// Plan UUID, lot 4b (pédagogie) : séance, créneau de rendez-vous ou professeur désignés par leur uuid suivent
    /// exactement le même chemin que l'entier, contrôles compris.
    /// </summary>
    public class PublicIdPedagogyTests
    {
        private const int Prof = 50, AutreProf = 51;

        private static TestApplicationDbContext Seed()
        {
            var db = TestApplicationDbContext.Create($"pidpeda-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = Prof, Email = "p@t.l", FirstName = "P", LastName = "P", PasswordHash = "x", Role = "teacher" },
                new User { Id = AutreProf, Email = "q@t.l", FirstName = "Q", LastName = "Q", PasswordHash = "x", Role = "teacher" });
            db.TeacherMeetingSlots.AddRange(
                new TeacherMeetingSlot { Id = 5, TeacherUserId = Prof, StartsAt = DateTime.UtcNow.AddDays(3) },
                new TeacherMeetingSlot { Id = 6, TeacherUserId = AutreProf, StartsAt = DateTime.UtcNow.AddDays(3) });
            db.Sessions.Add(new Session { Id = 42, Title = "Live", CreatedBy = Prof, StartDate = DateTime.UtcNow.AddDays(1), EndDate = DateTime.UtcNow.AddDays(1).AddHours(1) });
            db.SaveChanges();
            return db;
        }

        private static ControllerContext As(ApplicationDbContext db, int userId, string role) => new()
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = new ServiceCollection().AddSingleton(db).BuildServiceProvider(),
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", userId.ToString()), new Claim("role", role), new Claim(ClaimTypes.Role, role) }, "test")),
            },
        };

        private static ParentTeacherMeetingsController Meetings(ApplicationDbContext db, int userId) =>
            new(db, Mock.Of<INtfyService>(), NullLogger<ParentTeacherMeetingsController>.Instance) { ControllerContext = As(db, userId, "teacher") };

        private static int Status(IActionResult r) => r switch { ObjectResult o => o.StatusCode ?? 200, StatusCodeResult s => s.StatusCode, _ => 200 };

        [Fact]
        public async Task SupprimerSonCreneau_ParUuid()
        {
            using var db = Seed();
            var uuid = db.TeacherMeetingSlots.Single(s => s.Id == 5).PublicId.ToString();
            Assert.IsType<OkObjectResult>(await Meetings(db, Prof).DeleteSlot(uuid));
            Assert.True(db.TeacherMeetingSlots.Single(s => s.Id == 5).IsDeleted);
        }

        [Fact]
        public async Task CreneauDUnAutreProfesseur_MemeRefusParUuidQueParEntier()
        {
            using var db = Seed();
            var parEntier = Status(await Meetings(db, Prof).DeleteSlot("6"));
            var parUuid = Status(await Meetings(db, Prof).DeleteSlot(db.TeacherMeetingSlots.Single(s => s.Id == 6).PublicId.ToString()));
            Assert.Equal(404, parEntier);
            Assert.Equal(parEntier, parUuid);
            Assert.False(db.TeacherMeetingSlots.Single(s => s.Id == 6).IsDeleted);
        }

        [Fact]
        public async Task Seance_ParUuid_MemeIdentifiantEntierAuService()
        {
            using var db = Seed();
            var service = new Mock<ITeachingSessionService>();
            service.Setup(s => s.GetByIdAsync(42, Prof)).ReturnsAsync(new TeachingSessionDto { Id = 42, Title = "Live" });
            var ctl = new SessionsController(service.Object, new Mock<IHttpClientFactory>(MockBehavior.Strict).Object) { ControllerContext = As(db, Prof, "teacher") };

            Assert.IsType<OkObjectResult>(await ctl.Get("42"));
            Assert.IsType<OkObjectResult>(await ctl.Get(db.Sessions.Single().PublicId.ToString()));
            service.Verify(s => s.GetByIdAsync(42, Prof), Times.Exactly(2));
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task ReferenceInvalideOuInconnue_404(string reference)
        {
            using var db = Seed();
            Assert.IsType<NotFoundResult>(await Meetings(db, Prof).DeleteSlot(reference));
            Assert.IsType<NotFoundResult>(await Meetings(db, Prof).FreeSlots(reference));
            var service = new Mock<ITeachingSessionService>(MockBehavior.Strict);
            var ctl = new SessionsController(service.Object, new Mock<IHttpClientFactory>(MockBehavior.Strict).Object) { ControllerContext = As(db, Prof, "teacher") };
            Assert.IsType<NotFoundResult>(await ctl.Get(reference));
            Assert.DoesNotContain(db.TeacherMeetingSlots, s => s.IsDeleted);
        }

        [Fact]
        public void MigrationSql_DoteLesCinqTables()
        {
            string? path = null;
            for (var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = System.IO.Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_4b_Pedagogie.sql");
                if (System.IO.File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            var sql = System.IO.File.ReadAllText(path!);
            foreach (var t in new[] { "Assignments", "Sessions", "TeacherMeetingSlots", "ParentTeacherMeetings", "VisioEnregistrements" })
                Assert.Contains($"SELECT winplus_ensure_public_id('{t}');", sql);
        }
    }
}
