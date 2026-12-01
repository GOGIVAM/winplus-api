using System;
using System.IO;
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
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Plan UUID, lot 3b (tutorat authentifié) : une réservation désignée par son uuid conduit le service au MÊME
    /// identifiant entier que l'ancienne forme, donc aux mêmes contrôles (participant, tuteur, administration).
    /// </summary>
    public class PublicIdTutoringTests
    {
        private const int Tuteur = 50, Eleve = 30;

        private static (TestApplicationDbContext Db, TutorBooking B) Seed()
        {
            var db = TestApplicationDbContext.Create($"pidtut-{Guid.NewGuid()}");
            var start = DateTime.UtcNow.AddDays(2);
            var booking = new TutorBooking
            {
                Id = 77, TutorProfileId = 1, StudentUserId = Eleve, PayerUserId = Eleve,
                SessionDate = DateOnly.FromDateTime(start), StartTime = new TimeSpan(10, 0, 0), EndTime = new TimeSpan(11, 0, 0),
                PriceXaf = 10000,
            };
            db.TutorBookings.Add(booking);
            db.SaveChanges();
            return (db, booking);
        }

        private static TutorSessionMaterialController Material(ApplicationDbContext db, Mock<ITutorSessionMaterialService> service) =>
            new(service.Object)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        RequestServices = new ServiceCollection().AddSingleton<ApplicationDbContext>(db).BuildServiceProvider(),
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", Tuteur.ToString()), new Claim(ClaimTypes.Role, "teacher") }, "test")),
                    },
                },
            };

        [Fact]
        public async Task Reservation_ParUuid_MemeIdentifiantEntierQueParEntier()
        {
            var (db, b) = Seed();
            using (db)
            {
                var service = new Mock<ITutorSessionMaterialService>();
                service.Setup(s => s.GetAsync(Tuteur, 77)).ReturnsAsync(new TutorSessionMaterialViewDto());

                Assert.IsType<OkObjectResult>(await Material(db, service).Get("77"));
                Assert.IsType<OkObjectResult>(await Material(db, service).Get(b.PublicId.ToString()));
                service.Verify(s => s.GetAsync(Tuteur, 77), Times.Exactly(2));
            }
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task Reservation_ReferenceInvalideOuInconnue_404_SansAppelerLeService(string reference)
        {
            var (db, _) = Seed();
            using (db)
            {
                var service = new Mock<ITutorSessionMaterialService>(MockBehavior.Strict);
                Assert.IsType<NotFoundResult>(await Material(db, service).Get(reference));
                service.VerifyNoOtherCalls();
            }
        }

        [Fact]
        public void NouvellesEntitesDuTutorat_RecoiventUnIdentifiantPublic()
        {
            Assert.NotEqual(Guid.Empty, new TutorBooking().PublicId);
            Assert.NotEqual(Guid.Empty, new TutorEngagement().PublicId);
            Assert.NotEqual(Guid.Empty, new TutorAssignment().PublicId);
            Assert.NotEqual(Guid.Empty, new TutorProfile().PublicId);
            Assert.NotEqual(Guid.Empty, new TutorVerificationInterview().PublicId);
            Assert.NotEqual(Guid.Empty, new TutorIdentityCheck().PublicId);
            Assert.NotEqual(Guid.Empty, new TutorInstitutionEndorsement().PublicId);
            Assert.NotEqual(Guid.Empty, new TutorReport().PublicId);
        }

        [Fact]
        public void MigrationSql_DoteLesHuitTables()
        {
            string? path = null;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_3b_Tutorat.sql");
                if (File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            var sql = File.ReadAllText(path!);
            foreach (var t in new[] { "TutorBookings", "TutorEngagements", "TutorAssignments", "TutorProfiles", "TutorIdentityChecks",
                                      "TutorVerificationInterviews", "TutorInstitutionEndorsements", "TutorReports" })
                Assert.Contains($"SELECT winplus_ensure_public_id('{t}');", sql);
            Assert.True(string.CompareOrdinal("SQL_PublicId_2b1_Comptes.sql", "SQL_PublicId_3b_Tutorat.sql") < 0);
        }
    }
}
