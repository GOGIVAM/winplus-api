using System;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : un élève ou un professeur rattaché à un établissement (même InstitutionId)
    /// validait ou rejetait les demandes d'accès réservées à l'établissement, et acceptait ou révoquait les
    /// rattachements de professeurs. Seul le compte de l'établissement agit au nom de l'établissement.
    /// </summary>
    public class InstitutionNetworkRoleTests
    {
        private const int Etab = 27, CompteEtab = 1, Eleve = 2, ProfMembre = 3, ProfCandidat = 4, EleveCible = 5;

        private static (TestApplicationDbContext Db, InstitutionNetworkController Ctl) Build(int callerId, string role)
        {
            var db = TestApplicationDbContext.Create($"instnet-{Guid.NewGuid()}");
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
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                        {
                            new Claim("user_id", callerId.ToString()), new Claim("role", role), new Claim(ClaimTypes.Role, role),
                        }, "test")),
                    },
                },
            };
            return (db, ctl);
        }

        [Theory]
        [InlineData(Eleve, "student")]
        [InlineData(ProfMembre, "teacher")]
        public async Task MembreRattache_NAgitPasAuNomDeLEtablissement(int caller, string role)
        {
            var (db, ctl) = Build(caller, role);
            using (db)
            {
                Assert.IsType<ForbidResult>(await ctl.AcceptAccessRequest("1"));
                Assert.IsType<ForbidResult>(await ctl.RejectAccessRequest("1"));
                Assert.IsType<ForbidResult>(await ctl.AcceptAffiliation("1"));
                Assert.IsType<ForbidResult>(await ctl.RevokeAffiliation("1")); // rattachement d'un autre professeur
                Assert.Equal("pending", db.TeacherStudentAccessRequests.Find(1)!.Status);
                Assert.Equal("institution", db.TeacherStudentAccessRequests.Find(1)!.Stage);
                Assert.Equal("pending", db.InstitutionTeacherLinks.Find(1)!.Status);
                Assert.NotNull(db.InstitutionTeacherLinks.Find(1));
            }
        }

        [Fact]
        public async Task LeCompteEtablissement_GereSesRattachements()
        {
            var (db, ctl) = Build(CompteEtab, "institution");
            using (db)
            {
                Assert.IsType<OkObjectResult>(await ctl.RevokeAffiliation("2"));
                Assert.Null(db.InstitutionTeacherLinks.Find(2));
            }
        }
    }
}
