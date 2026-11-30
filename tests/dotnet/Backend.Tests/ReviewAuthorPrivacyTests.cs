using System;
using System.Linq;
using System.Threading.Tasks;
using Backend.Models.Entities;
using Backend.Repositories;
using Backend.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : les avis publics (répétiteurs, sujets) montraient le nom complet et la photo
    /// de l'élève auteur, sans connexion. Le public ne voit plus que « Prénom I. », sans photo ;
    /// l'auteur garde son nom complet sur ses propres avis.
    /// </summary>
    public class ReviewAuthorPrivacyTests
    {
        [Theory]
        [InlineData("Thierry", "Terminale C", "Thierry T.")]
        [InlineData("  ulrich ", " enfant unique", "ulrich E.")]
        [InlineData("Awa", null, "Awa")]
        [InlineData("Awa", "   ", "Awa")]
        [InlineData(null, "Mbarga", "M.")]
        [InlineData(null, null, null)]
        [InlineData(" ", "", null)]
        public void PublicName_PrenomEtInitialeSeulement(string? prenom, string? nom, string? attendu)
            => Assert.Equal(attendu, ReviewAuthorPrivacy.PublicName(prenom, nom));

        [Fact]
        public async Task AvisDeRepetiteur_ListePublique_SansNomDeFamilleNiPhoto()
        {
            using var db = TestApplicationDbContext.Create($"tutorrev-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = 50, Email = "tuteur@test.local", FirstName = "Paul", LastName = "Prof", Role = "teacher" },
                new User { Id = 60, Email = "eleve@test.local", FirstName = "Thierry", LastName = "Terminale C", Role = "student", AvatarUrl = "https://cdn.test/eleve60.jpg" });
            db.TutorProfiles.Add(new TutorProfile { Id = 7, UserId = 50 });
            db.TutorReviews.Add(new TutorReview { Id = 1, TutorBookingId = 11, TutorProfileId = 7, StudentUserId = 60, Rating = 5, Comment = "Très clair" });
            await db.SaveChangesAsync();

            var avis = await new TutorReviewService(db, Mock.Of<INtfyService>()).GetForTutorAsync(50, 1, 10);

            var a = Assert.Single(avis);
            Assert.Equal("Thierry T.", a.StudentName);
            Assert.Null(a.StudentAvatarUrl);
            Assert.Equal("Très clair", a.Comment);
        }

        [Fact]
        public async Task AvisDeSujet_VuesPubliquesAnonymisees_MaisPasLesAvisDeLAuteur()
        {
            using var db = TestApplicationDbContext.Create($"subjrev-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = 70, Email = "auteur@test.local", FirstName = "Ulrich", LastName = "Enfant Unique", Role = "student", AvatarUrl = "https://cdn.test/eleve70.jpg" },
                new User { Id = 71, Email = "prof71@test.local", FirstName = "Awa", LastName = "Mbarga", Role = "teacher" });
            db.Subjects.Add(new Subject { Id = 9, Title = "BAC C 2024", Price = 1000, IsPublished = true, AuthorUserId = 71, PlatformCommissionRate = 0.2m });
            db.Reviews.Add(new Review { Id = 3, UserId = 70, SubjectId = 9, Rating = 5, Comment = "Utile" });
            await db.SaveChangesAsync();

            var repo = new ReviewRepository(db, NullLogger<ReviewRepository>.Instance);
            var service = new ReviewService(repo, db, NullLogger<ReviewService>.Instance);

            var liste = Assert.Single(await service.GetSubjectReviewsAsync(9, 1, 10));
            Assert.Equal("Ulrich E.", liste.UserName);
            Assert.Null(liste.UserAvatar);

            var seul = await service.GetReviewAsync(3);
            Assert.NotNull(seul);
            Assert.Equal("Ulrich E.", seul!.UserName);
            Assert.Null(seul.UserAvatar);

            var temoignage = Assert.Single(await service.GetTopReviewsAsync());
            Assert.Equal("Ulrich E.", temoignage.UserName);
            Assert.Null(temoignage.UserAvatar);

            // Ses propres avis (connecté) : inchangé.
            var miens = Assert.Single(await service.GetUserReviewsAsync(70));
            Assert.Equal("Ulrich Enfant Unique", miens.UserName);
            Assert.Equal("https://cdn.test/eleve70.jpg", miens.UserAvatar);
        }
    }
}
