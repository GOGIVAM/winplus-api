using System;
using System.Linq;
using System.Threading.Tasks;
using Backend.Models.Entities;
using Backend.Services;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 (décision de Georges) : on n'ajoute à un groupe de discussion que des personnes
    /// déjà en relation avec soi. Auparavant n'importe quel compte pouvait y être ajouté.
    /// </summary>
    public class GroupMemberRelationsTests
    {
        private const int Me = 1, Parent = 2, Prof = 3, Camarade = 4, Etudiant = 5, Correspondant = 6,
            CoMembre = 7, Inconnu = 8, Enfant = 9, Etab = 10, Collegue = 11, LienEnAttente = 12;

        private static TestApplicationDbContext Seed()
        {
            var db = TestApplicationDbContext.Create($"grprel-{Guid.NewGuid()}");
            foreach (var id in Enumerable.Range(1, 12))
                db.Users.Add(new User { Id = id, Email = $"u{id}@t.l", Role = id == Etab ? "institution" : "student", InstitutionId = id is Me or Etab or Collegue ? 5 : null });
            db.ParentStudentLinks.Add(new ParentStudentLink { Id = 1, ParentId = Parent, StudentId = Me, Status = "accepted" });
            db.TeacherStudentLinks.Add(new TeacherStudentLink { Id = 1, TeacherId = Prof, StudentId = Me, Status = "accepted" });
            db.TeacherStudentLinks.Add(new TeacherStudentLink { Id = 2, TeacherId = LienEnAttente, StudentId = Me, Status = "pending" });
            db.TeacherClasses.Add(new TeacherClass { Id = 1, TeacherId = 99, Name = "Tle C" });
            db.TeacherClassStudents.AddRange(
                new TeacherClassStudent { Id = 1, TeacherClassId = 1, StudentId = Me },
                new TeacherClassStudent { Id = 2, TeacherClassId = 1, StudentId = Camarade });
            db.StudyGroups.Add(new StudyGroup { Id = 1, OwnerId = Me, Name = "Révisions", JoinCode = "ABCDEFGH", IsActive = true });
            db.StudyGroupMembers.AddRange(
                new StudyGroupMember { Id = 1, StudyGroupId = 1, UserId = Me },
                new StudyGroupMember { Id = 2, StudyGroupId = 1, UserId = Etudiant });
            db.DirectMessages.Add(new DirectMessage { Id = 1, FromUserId = Correspondant, ToUserId = Me, Content = "Salut" });
            db.ChatGroups.Add(new ChatGroup { Id = 1, Name = "Projet", CreatorId = CoMembre });
            db.ChatGroupMembers.AddRange(
                new ChatGroupMember { Id = 1, ChatGroupId = 1, UserId = Me, Role = "member" },
                new ChatGroupMember { Id = 2, ChatGroupId = 1, UserId = CoMembre, Role = "admin" });
            db.SaveChanges();
            return db;
        }

        [Fact]
        public async Task SeulesLesPersonnesEnRelationSontRetenues()
        {
            using var db = Seed();
            var all = Enumerable.Range(2, 11).ToArray();

            var linked = await GroupMemberRelations.LinkedAmongAsync(db, Me, all);

            Assert.Equal(new[] { Parent, Prof, Camarade, Etudiant, Correspondant, CoMembre, Etab }.OrderBy(x => x), linked.OrderBy(x => x));
            Assert.DoesNotContain(Inconnu, linked);
            Assert.DoesNotContain(LienEnAttente, linked);   // lien non accepté
            Assert.DoesNotContain(Collegue, linked);        // même établissement mais pas un compte d'établissement
            Assert.DoesNotContain(Enfant, linked);
        }

        [Fact]
        public async Task LEtablissementPeutAjouterSesComptesRattaches()
        {
            using var db = Seed();
            var linked = await GroupMemberRelations.LinkedAmongAsync(db, Etab, new[] { Me, Collegue, Inconnu });
            Assert.Equal(new[] { Me, Collegue }.OrderBy(x => x), linked.OrderBy(x => x));
        }

        [Fact]
        public async Task LeProfesseurDeLaClasseEnseigneeEstEnRelationAvecSesEleves()
        {
            using var db = Seed();
            var linked = await GroupMemberRelations.LinkedAmongAsync(db, 99, new[] { Me, Camarade, Inconnu });
            Assert.Equal(new[] { Me, Camarade }.OrderBy(x => x), linked.OrderBy(x => x));
        }
    }
}
