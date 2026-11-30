using System;
using System.Linq;
using System.Threading.Tasks;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : le forum public (sans connexion) montrait le nom complet des élèves et parents.
    /// Élèves, parents et autres comptes : « Prénom I. ». Professeurs, établissements, admins : nom complet.
    /// </summary>
    public class ForumAuthorPrivacyTests
    {
        [Theory]
        [InlineData("Thierry", "Terminale C", "student", "Thierry T.")]
        [InlineData("Boris", "Troisième", "parent", "Boris T.")]
        [InlineData("Brian", "Upper Sixth", null, "Brian U.")]
        [InlineData("Brian", "Upper Sixth", "enfant", "Brian U.")]
        [InlineData("Awa", "Mbarga", "teacher", "Awa Mbarga")]
        [InlineData("Jean", "Directeur", "institution", "Jean Directeur")]
        [InlineData("Equipe", "WinPlus", "admin", "Equipe WinPlus")]
        [InlineData("", "", "teacher", null)]
        public void ForumName_SelonLeRole(string? prenom, string? nom, string? role, string? attendu)
            => Assert.Equal(attendu, ReviewAuthorPrivacy.ForumName(prenom, nom, role));

        [Fact]
        public async Task Forum_ListesEtDetail_EleveAnonymiseProfesseurEnClair()
        {
            using var db = TestApplicationDbContext.Create($"forumpriv-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = 1, Email = "eleve@t.l", Role = "student", FirstName = "Thierry", LastName = "Terminale C" },
                new User { Id = 2, Email = "prof@t.l", Role = "teacher", FirstName = "Awa", LastName = "Mbarga" });
            db.ForumThreads.Add(new ForumThread { Id = 10, UserId = 1, Title = "Limites", Content = "Aide", Category = "maths", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow });
            db.ForumPosts.Add(new ForumPost { Id = 20, ThreadId = 10, UserId = 2, Content = "Voici", CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
            var svc = new ForumService(db, NullLogger<ForumService>.Instance);

            var liste = await svc.GetThreadsAsync(null, 1, 10);
            Assert.Equal("Thierry T.", Assert.Single(liste.Threads).AuthorName);

            Assert.Equal("Thierry T.", (await svc.GetThreadByIdAsync(10)).AuthorName);

            var reponses = await svc.GetPostsAsync(10);
            Assert.Equal("Awa Mbarga", Assert.Single(reponses.Posts).AuthorName);
        }
    }
}
