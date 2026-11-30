using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Plan UUID, lot 1 (catalogue public) : épreuves et examens dotés d'un identifiant public ; l'API accepte
    /// l'entier ou l'uuid (double forme) ; les réponses portent publicId (et le slug décoratif des épreuves).
    /// </summary>
    public class PublicIdCatalogueTests
    {
        // ── Slug ─────────────────────────────────────────────────────────────

        [Theory]
        [InlineData("BAC C Mathématiques 2024", "bac-c-mathematiques-2024")]
        [InlineData("  Épreuve d'Économie : sujet n°2 !  ", "epreuve-d-economie-sujet-n-2")]
        [InlineData("Cœur & âme — Lycée", "coeur-ame-lycee")]
        [InlineData("---", "")]
        [InlineData(null, "")]
        public void Slug_MinusculesSansAccentsTirets(string? titre, string attendu) => Assert.Equal(attendu, Slugs.FromTitle(titre));

        [Fact]
        public void Slug_LimiteA80CaracteresSansTiretFinal()
        {
            var slug = Slugs.FromTitle(string.Join(" ", Enumerable.Repeat("algebre", 30)));
            Assert.True(slug.Length <= Slugs.MaxLength);
            Assert.False(slug.EndsWith('-'));
        }

        [Fact]
        public async Task Slug_SuitLeTitreAvantPublication_PuisEstFige()
        {
            using var db = TestApplicationDbContext.Create($"slug-{Guid.NewGuid()}");
            var s = new Subject { Id = 1, Title = "Brouillon", Price = 0, IsPublished = false };
            db.Subjects.Add(s);
            await db.SaveChangesAsync();
            Assert.Equal("brouillon", s.Slug);

            s.Title = "BAC D Physique";
            await db.SaveChangesAsync();
            Assert.Equal("bac-d-physique", s.Slug);

            s.IsPublished = true;
            await db.SaveChangesAsync();
            s.Title = "Titre corrigé après publication";
            await db.SaveChangesAsync();
            Assert.Equal("bac-d-physique", s.Slug); // adresse canonique stable
            Assert.NotEqual(Guid.Empty, s.PublicId);
        }

        // ── API : double forme ───────────────────────────────────────────────

        private static (TestApplicationDbContext Db, SubjectsController Ctl, Subject S) Build()
        {
            var db = TestApplicationDbContext.Create($"pidcat-{Guid.NewGuid()}");
            var subject = new Subject { Id = 182, Title = "BAC C Maths 2024", Price = 0, IsPublished = true };
            db.Subjects.Add(subject);
            db.SaveChanges();
            var service = new Mock<ISubjectService>();
            service.Setup(x => x.GetSubjectByIdAsync(182)).ReturnsAsync(subject);
            var ctl = new SubjectsController(service.Object, db, NullLogger<SubjectsController>.Instance,
                Mock.Of<IFastApiClient>(), new ConfigurationBuilder().Build(), Mock.Of<IStorageService>(),
                Mock.Of<IContentAccessService>(), Mock.Of<IDocumentWatermarkService>(), Mock.Of<IWalletService>(),
                Mock.Of<INtfyService>(), Mock.Of<ICatalogCommissionService>(), Mock.Of<ICatalogRemovalService>(),
                Mock.Of<IPreviewPdfCache>())
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            };
            return (db, ctl, subject);
        }

        private static JsonElement Json(IActionResult r) =>
            JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(r).Value)).RootElement;

        [Fact]
        public async Task Epreuve_ParEntierEtParUuid_MemeReponseAvecPublicIdEtSlug()
        {
            var (db, ctl, s) = Build();
            using (db)
            {
                var parEntier = Json(await ctl.GetById("182"));
                var parUuid = Json(await ctl.GetById(s.PublicId.ToString()));
                Assert.Equal(182, parUuid.GetProperty("id").GetInt32());
                Assert.Equal(s.PublicId, parUuid.GetProperty("publicId").GetGuid());
                Assert.Equal("bac-c-maths-2024", parUuid.GetProperty("slug").GetString());
                Assert.Equal(parEntier.GetRawText(), parUuid.GetRawText());
            }
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("0")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")] // uuid inconnu
        public async Task Epreuve_ReferenceInvalideOuInconnue_404(string reference)
        {
            var (db, ctl, _) = Build();
            using (db)
                Assert.IsType<NotFoundResult>(await ctl.GetById(reference));
        }

        // ── Migration SQL du lot ─────────────────────────────────────────────

        [Fact]
        public void MigrationSql_DoteSubjectsEtExams_EtRemplitLeSlug()
        {
            string? path = null;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_1_Catalogue.sql");
                if (File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            var sql = File.ReadAllText(path!);
            Assert.Contains("SELECT winplus_ensure_public_id('Subjects');", sql);
            Assert.Contains("SELECT winplus_ensure_public_id('Exams');", sql);
            Assert.Contains("ADD COLUMN IF NOT EXISTS \"Slug\"", sql);
            Assert.Contains("WHERE \"Slug\" IS NULL", sql);
            // Trié après le socle qui définit la fonction (deploy.sh applique les SQL_*.sql par ordre alphabétique).
            Assert.True(string.CompareOrdinal("SQL_PublicId_0_Socle.sql", "SQL_PublicId_1_Catalogue.sql") < 0);
        }
    }
}
