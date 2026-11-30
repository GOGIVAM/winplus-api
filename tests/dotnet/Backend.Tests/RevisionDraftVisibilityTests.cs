using System.Linq;
using System.Threading.Tasks;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : un brouillon (fiche de l'administration non publiée) était lisible sans connexion,
    /// par exemple en cherchant son titre (POST /revisions/filter). Seule l'administration voit les brouillons.
    /// </summary>
    public class RevisionDraftVisibilityTests
    {
        private static (TestApplicationDbContext Db, RevisionService Svc) Build()
        {
            var db = TestApplicationDbContext.Create();
            db.Revisions.AddRange(
                new Revision { Id = 1, Title = "Brouillon secret", Subject = "Maths", Topic = "Limites", Type = "summary", IsPublished = false },
                new Revision { Id = 2, Title = "Fiche publiée", Subject = "Maths", Topic = "Limites", Type = "summary", IsPublished = true });
            db.SaveChanges();
            return (db, new RevisionService(db, new Mock<IFastApiClient>().Object));
        }

        [Fact]
        public async Task Public_NeVoitJamaisUnBrouillon()
        {
            var (db, svc) = Build();
            using (db)
            {
                Assert.Empty(await svc.GetRevisionsAsync(new RevisionSearchFilterDto { SearchTerm = "Brouillon" }));
                Assert.Empty(await svc.GetRevisionsAsync(new RevisionSearchFilterDto { SearchTerm = "Brouillon", OnlyPublished = false }));
                Assert.Equal(new[] { 2 }, (await svc.GetAllRevisionsAsync()).Select(r => r.Id));
                Assert.Equal(new[] { 2 }, (await svc.GetRevisionsBySubjectAsync("Maths")).Select(r => r.Id));
                Assert.Equal(new[] { 2 }, (await svc.SearchRevisionsAsync("Limites")).Select(r => r.Id));
                Assert.Null(await svc.GetRevisionByIdAsync(1));
                Assert.NotNull(await svc.GetRevisionByIdAsync(2));
            }
        }

        [Fact]
        public async Task Administration_VoitLesBrouillons()
        {
            var (db, svc) = Build();
            using (db)
            {
                Assert.Single(await svc.GetRevisionsAsync(new RevisionSearchFilterDto { SearchTerm = "Brouillon" }, includeUnpublished: true));
                Assert.Equal(2, (await svc.GetAllRevisionsAsync(includeUnpublished: true)).Count());
                Assert.NotNull(await svc.GetRevisionByIdAsync(1, includeUnpublished: true));
            }
        }
    }
}
