using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : un élève ou un professeur rattaché à un établissement (même InstitutionId)
    /// lisait les indicateurs de direction et l'annuaire des élèves (noms, e-mails, matricules).
    /// Seuls le compte de l'établissement et l'administration y accèdent.
    /// </summary>
    public class InstitutionManagementAccessTests
    {
        private const int Etab = 27;

        private static (TestApplicationDbContext Db, InstitutionStudentsController Ctl) Build(int userId, string role)
        {
            var db = TestApplicationDbContext.Create($"etab-{System.Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = 1, Email = "etab@t.l", Role = "institution", InstitutionId = Etab },
                new User { Id = 2, Email = "eleve@t.l", Role = "student", InstitutionId = Etab, FirstName = "Awa" },
                new User { Id = 3, Email = "prof@t.l", Role = "teacher", InstitutionId = Etab },
                new User { Id = 4, Email = "admin@t.l", Role = "admin" },
                new User { Id = 5, Email = "autre-etab@t.l", Role = "institution", InstitutionId = 99 });
            db.InstitutionStudents.Add(new InstitutionStudent { Id = 1, InstitutionId = Etab, StudentId = 2, Level = "Terminale" });
            db.SaveChanges();

            var services = new ServiceCollection().BuildServiceProvider();
            var ctl = new InstitutionStudentsController(db, NullLogger<InstitutionStudentsController>.Instance,
                services.GetRequiredService<IServiceScopeFactory>())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        RequestServices = services,
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", userId.ToString()), new Claim("role", role) }, "test")),
                    },
                },
            };
            return (db, ctl);
        }

        private static int? Status(IActionResult r) => r switch
        {
            ObjectResult o => o.StatusCode ?? 200,
            StatusCodeResult s => s.StatusCode,
            _ => null,
        };

        [Theory]
        [InlineData(2, "student")]
        [InlineData(3, "teacher")]
        [InlineData(5, "institution")] // autre établissement
        public async Task Rattache_NonEtablissement_EstRefuse(int userId, string role)
        {
            var (db, ctl) = Build(userId, role);
            using (db)
            {
                Assert.Equal(403, Status(await ctl.GetStudents(Etab.ToString(), null, null, null, null)));
                Assert.Equal(403, Status(await ctl.GetKpis(Etab.ToString())));
                Assert.Equal(403, Status(await ctl.GetSubjectStats(Etab.ToString())));
            }
        }

        [Theory]
        [InlineData(1, "institution")]
        [InlineData(4, "admin")]
        public async Task EtablissementEtAdmin_GardentLAnnuaire(int userId, string role)
        {
            var (db, ctl) = Build(userId, role);
            using (db)
            {
                Assert.Equal(200, Status(await ctl.GetStudents(Etab.ToString(), null, null, null, null)));
            }
        }
    }
}
