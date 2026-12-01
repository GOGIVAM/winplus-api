using System;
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
    /// Plan UUID, lot 5 (établissements) : une demande d'accès ou un rattachement désignés par leur uuid suivent
    /// exactement le même chemin que l'entier, y compris le refus réservé au compte de l'établissement.
    /// </summary>
    public class PublicIdInstitutionTests
    {
        private const int Etab = 27, CompteEtab = 1, Eleve = 2, ProfMembre = 3, ProfCandidat = 4, EleveCible = 5;

        private static (TestApplicationDbContext Db, InstitutionNetworkController Ctl) Build(int callerId, string role)
        {
            var db = TestApplicationDbContext.Create($"pid5-{Guid.NewGuid()}");
            db.Institutions.Add(new Institution { Id = Etab, Name = "Lycée de test", Country = "Cameroun" });
            db.Users.AddRange(
                new User { Id = CompteEtab, Email = "etab@t.l", Role = "institution", InstitutionId = Etab },
                new User { Id = Eleve, Email = "eleve@t.l", Role = "student", InstitutionId = Etab },
                new User { Id = ProfMembre, Email = "prof@t.l", Role = "teacher", InstitutionId = Etab },
                new User { Id = ProfCandidat, Email = "cand@t.l", Role = "teacher" },
                new User { Id = EleveCible, Email = "cible@t.l", Role = "student", InstitutionId = Etab });
            db.TeacherStudentAccessRequests.Add(new TeacherStudentAccessRequest
            {
                Id = 1, TeacherId = ProfCandidat, StudentId = EleveCible, InstitutionId = Etab, Status = "pending", Stage = "institution",
            });
            db.InstitutionTeacherLinks.AddRange(
                new InstitutionTeacherLink { Id = 1, InstitutionId = Etab, TeacherId = ProfCandidat, Status = "pending", InitiatedBy = ProfCandidat },
                new InstitutionTeacherLink { Id = 2, InstitutionId = Etab, TeacherId = ProfMembre, Status = "accepted", InitiatedBy = CompteEtab });
            db.SaveChanges();

            var ctl = new InstitutionNetworkController(db, NullLogger<InstitutionNetworkController>.Instance,
                Mock.Of<INtfyService>(), Mock.Of<ITutorVerificationService>())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        RequestServices = new ServiceCollection().AddSingleton<ApplicationDbContext>(db).BuildServiceProvider(),
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("user_id", callerId.ToString()), new Claim("role", role), new Claim(ClaimTypes.Role, role),
                        }, "test")),
                    },
                },
            };
            return (db, ctl);
        }

        private static string Uuid(ApplicationDbContext db, int linkId) => db.InstitutionTeacherLinks.Find(linkId)!.PublicId.ToString();

        [Fact]
        public async Task MembreRattache_MemeRefusParUuidQueParEntier()
        {
            var (db, ctl) = Build(ProfMembre, "teacher");
            using (db)
            {
                var demande = db.TeacherStudentAccessRequests.Find(1)!.PublicId.ToString();
                Assert.IsType<ForbidResult>(await ctl.AcceptAccessRequest(demande));
                Assert.IsType<ForbidResult>(await ctl.RevokeAffiliation(Uuid(db, 1)));
                Assert.Equal("pending", db.TeacherStudentAccessRequests.Find(1)!.Status);
                Assert.NotNull(db.InstitutionTeacherLinks.Find(1));
            }
        }

        [Fact]
        public async Task CompteEtablissement_RevoqueParUuid()
        {
            var (db, ctl) = Build(CompteEtab, "institution");
            using (db)
            {
                Assert.IsType<OkObjectResult>(await ctl.RevokeAffiliation(Uuid(db, 2)));
                Assert.Null(db.InstitutionTeacherLinks.Find(2));
            }
        }

        [Fact]
        public async Task UuidDUneAutreTable_Introuvable()
        {
            // Un uuid de rattachement présenté comme demande d'accès ne désigne rien : 404, rien ne bouge.
            var (db, ctl) = Build(CompteEtab, "institution");
            using (db)
            {
                Assert.IsType<NotFoundResult>(await ctl.AcceptAccessRequest(Uuid(db, 1)));
                Assert.IsType<NotFoundResult>(await ctl.RevokeAffiliation("abc"));
                Assert.Equal("pending", db.TeacherStudentAccessRequests.Find(1)!.Status);
                Assert.NotNull(db.InstitutionTeacherLinks.Find(1));
            }
        }

        [Fact]
        public void MigrationSql_DoteLesTreizeTables()
        {
            string? path = null;
            for (var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = System.IO.Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_5_Etablissement.sql");
                if (System.IO.File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            var sql = System.IO.File.ReadAllText(path!);
            foreach (var t in new[] { "Institutions", "InstitutionLicenses", "InstitutionSeats", "TeacherClasses", "TeacherClassContents",
                                      "InstitutionTeacherLinks", "TeacherStudentAccessRequests", "ClassTimetableSlots", "ClassLogbookEntries",
                                      "InstitutionMockExams", "InstitutionHomework", "InstitutionBulletins", "InstitutionAnnouncements" })
                Assert.Contains($"SELECT winplus_ensure_public_id('{t}');", sql);
        }
    }
}
