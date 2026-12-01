using System;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// T19 (30/11) : un établissement n'ajoute à ses groupes que ses propres élèves, rattachés ET ayant accepté
    /// ce rattachement (actifs) ; un élève importé mais pas encore confirmé, désactivé ou d'ailleurs est refusé.
    /// </summary>
    public class InstitutionGroupMemberConsentTests
    {
        private const int Etab = 27, CompteEtab = 1;

        private static (TestApplicationDbContext Db, InstitutionMobileController Ctl) Build()
        {
            var db = TestApplicationDbContext.Create($"instgrp-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = CompteEtab, Email = "etab@t.l", Role = "institution", InstitutionId = Etab },
                new User { Id = 2, Email = "confirme@t.l", Role = "student" },
                new User { Id = 3, Email = "attente@t.l", Role = "student" },
                new User { Id = 4, Email = "inactif@t.l", Role = "student" },
                new User { Id = 5, Email = "ailleurs@t.l", Role = "student" });
            db.InstitutionStudents.AddRange(
                new InstitutionStudent { Id = 1, InstitutionId = Etab, StudentId = 2, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted },
                new InstitutionStudent { Id = 2, InstitutionId = Etab, StudentId = 3, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Pending },
                new InstitutionStudent { Id = 3, InstitutionId = Etab, StudentId = 4, IsActive = false, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted },
                new InstitutionStudent { Id = 4, InstitutionId = 99, StudentId = 5, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted });
            db.StudyGroups.Add(new StudyGroup { Id = 1, OwnerId = CompteEtab, Name = "Tle C", JoinCode = "ABCDEFGH", IsActive = true });
            db.SaveChanges();
            var ctl = new InstitutionMobileController(db, NullLogger<InstitutionMobileController>.Instance, Mock.Of<IHttpClientFactory>())
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", "1"), new Claim("role", "institution") }, "test")),
                    },
                },
            };
            return (db, ctl);
        }

        [Fact]
        public async Task EleveConfirme_EstAjoute()
        {
            var (db, ctl) = Build();
            using (db)
            {
                Assert.IsType<OkObjectResult>(await ctl.AddMember("1", new AddGroupMemberRequest("Confirme@t.l")));
                Assert.Single(db.StudyGroupMembers.Where(m => m.UserId == 2));
            }
        }

        [Theory]
        [InlineData("attente@t.l")]   // rattachement pas encore accepté
        [InlineData("inactif@t.l")]   // rattachement désactivé
        [InlineData("ailleurs@t.l")]  // élève d'un autre établissement
        [InlineData("inconnu@t.l")]   // aucune adresse
        public async Task AutresAdresses_SontRefusees(string email)
        {
            var (db, ctl) = Build();
            using (db)
            {
                Assert.IsType<NotFoundObjectResult>(await ctl.AddMember("1", new AddGroupMemberRequest(email)));
                Assert.Empty(db.StudyGroupMembers);
            }
        }
    }
}
