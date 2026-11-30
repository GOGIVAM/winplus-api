using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Socle de la migration vers les identifiants publics (plan UUID, lot 0) : double forme entier | uuid
    /// pendant la transition, sans aucune entité migrée.
    /// </summary>
    public class EntityRefTests
    {
        private sealed class Thing : IHasPublicId
        {
            public int Id { get; set; }
            public Guid PublicId { get; set; } = Guid.NewGuid();
            public string Name { get; set; } = "";
        }

        /// <summary>Contexte PostgreSQL jamais connecté : sert seulement à produire le SQL (ToQueryString).</summary>
        private sealed class SqlOnlyContext : DbContext
        {
            public DbSet<Thing> Things => Set<Thing>();
            // Dans la suite complète, d'autres tests ont déjà créé plus de vingt fournisseurs de services EF :
            // l'avertissement ManyServiceProvidersCreated est sans objet pour ce contexte jetable.
            protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseNpgsql("Host=localhost;Database=x")
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning));
            protected override void OnModelCreating(ModelBuilder b) => b.Entity<Thing>().ToTable("Things").HasPublicId();
        }

        // ── Lecture de la référence ──────────────────────────────────────────

        [Theory]
        [InlineData("42", 42)]
        [InlineData(" 7 ", 7)]
        [InlineData("2147483647", int.MaxValue)]
        public void Entier_Positif_EstLAncienneForme(string raw, int attendu)
        {
            Assert.True(EntityRef.TryParse(raw, out var r));
            Assert.Equal(attendu, r.Id);
            Assert.Null(r.PublicId);
        }

        [Theory]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        [InlineData("3F2504E0-4F89-11D3-9A0C-0305E82C3301")]
        [InlineData("3f2504e04f8911d39a0c0305e82c3301")]
        [InlineData("  3f2504e0-4f89-11d3-9a0c-0305e82c3301  ")]
        public void Uuid_EstLaNouvelleForme(string raw)
        {
            Assert.True(EntityRef.TryParse(raw, out var r));
            Assert.Equal(Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"), r.PublicId);
            Assert.Null(r.Id);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("0")]
        [InlineData("-5")]
        [InlineData("+5")]
        [InlineData("1 2")]
        [InlineData("2147483648")]          // au-delà d'un entier
        [InlineData("99999999999")]
        [InlineData("1e3")]
        [InlineData("١٢")]                  // chiffres arabes-indiens : refusés
        [InlineData("00000000-0000-0000-0000-000000000000")]
        [InlineData("{3f2504e0-4f89-11d3-9a0c-0305e82c3301}")]
        [InlineData("3f2504e0-4f89-11d3-9a0c")]
        [InlineData("abc")]
        [InlineData("1; DROP TABLE x")]
        public void Autre_Texte_EstRefuse(string? raw)
        {
            Assert.False(EntityRef.TryParse(raw, out var r));
            Assert.Equal(default, r);
        }

        // ── Filtre double forme ──────────────────────────────────────────────

        private static List<Thing> Data() => new()
        {
            new Thing { Id = 1, Name = "un" },
            new Thing { Id = 2, Name = "deux" },
        };

        [Fact]
        public void WhereRef_TrouveParLEntierOuParLUuid_LaMemeEntite()
        {
            var data = Data();
            var parEntier = data.AsQueryable().WhereRef(EntityRef.FromId(2)).Single();
            var parUuid = data.AsQueryable().WhereRef(EntityRef.FromPublicId(data[1].PublicId)).Single();
            Assert.Same(parEntier, parUuid);
            Assert.Equal("deux", parUuid.Name);
        }

        [Fact]
        public void WhereRef_ReferenceInconnueOuVide_NeTrouveRien()
        {
            var data = Data();
            Assert.Empty(data.AsQueryable().WhereRef(EntityRef.FromId(99)));
            Assert.Empty(data.AsQueryable().WhereRef(EntityRef.FromPublicId(Guid.NewGuid())));
            Assert.Empty(data.AsQueryable().WhereRef(default));
        }

        [Fact]
        public void WhereRef_SeTraduitEnUneSeuleComparaisonSql()
        {
            using var db = new SqlOnlyContext();
            var parUuid = db.Things.WhereRef(EntityRef.FromPublicId(Guid.NewGuid())).ToQueryString();
            var parEntier = db.Things.WhereRef(EntityRef.FromId(5)).ToQueryString();
            Assert.Contains("\"PublicId\" = ", parUuid);
            Assert.DoesNotContain("\"Id\" = ", parUuid);
            Assert.Contains("\"Id\" = ", parEntier);
            Assert.DoesNotContain("\"PublicId\" = ", parEntier);
        }

        [Fact]
        public void HasPublicId_PoseUnIndexUniqueEtUneValeurParDefautEnBase()
        {
            using var db = new SqlOnlyContext();
            var entity = db.Model.FindEntityType(typeof(Thing))!;
            var prop = entity.FindProperty(nameof(Thing.PublicId))!;
            Assert.Equal("gen_random_uuid()", prop.GetDefaultValueSql());
            var index = Assert.Single(entity.GetIndexes(), i => i.Properties.Single().Name == nameof(Thing.PublicId));
            Assert.True(index.IsUnique);
            Assert.Equal("IX_Things_PublicId", index.GetDatabaseName()); // même nom que winplus_ensure_public_id
        }

        [Fact]
        public void NouvelleEntite_RecoitUnIdentifiantPublicDifferent()
        {
            Assert.NotEqual(Guid.Empty, new Thing().PublicId);
            Assert.NotEqual(new Thing().PublicId, new Thing().PublicId);
        }

        // ── Contrainte de route {id:entityref} ───────────────────────────────

        [Theory]
        [InlineData("12", true)]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301", true)]
        [InlineData("popular", false)]   // un segment littéral n'est jamais pris pour un identifiant
        [InlineData("0", false)]
        [InlineData("", false)]
        public void ContrainteDeRoute_AccepteCeQueLitEntityRef(string segment, bool attendu)
        {
            var values = new Microsoft.AspNetCore.Routing.RouteValueDictionary { ["id"] = segment };
            Assert.Equal(attendu, new EntityRefRouteConstraint().Match(null, null, "id", values,
                Microsoft.AspNetCore.Routing.RouteDirection.IncomingRequest));
        }

        [Fact]
        public void ContrainteDeRoute_SansValeur_Refuse()
            => Assert.False(new EntityRefRouteConstraint().Match(null, null, "id",
                new Microsoft.AspNetCore.Routing.RouteValueDictionary(), Microsoft.AspNetCore.Routing.RouteDirection.IncomingRequest));

        // ── Gabarit SQL ──────────────────────────────────────────────────────

        [Fact]
        public void GabaritSql_EstAdditifIdempotentEtNePoseNotNullQuApresLeRemplissage()
        {
            var dir = AppContext.BaseDirectory;
            string? path = null;
            for (var d = new DirectoryInfo(dir); d != null && path == null; d = d.Parent)
            {
                var candidate = Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_0_Socle.sql");
                if (File.Exists(candidate)) path = candidate;
            }
            Assert.NotNull(path);
            var sql = File.ReadAllText(path!);

            Assert.Contains("CREATE OR REPLACE FUNCTION winplus_ensure_public_id", sql);
            Assert.Contains("ADD COLUMN IF NOT EXISTS \"PublicId\" uuid", sql);
            Assert.Contains("CREATE UNIQUE INDEX IF NOT EXISTS", sql);
            var body = sql[sql.IndexOf("CREATE OR REPLACE FUNCTION", StringComparison.Ordinal)..]; // hors commentaire d'en-tête
            Assert.True(body.IndexOf("SET NOT NULL", StringComparison.Ordinal) > body.IndexOf("gen_random_uuid() WHERE \"PublicId\" IS NULL", StringComparison.Ordinal));
            Assert.Contains("'IX_' || p_table || '_PublicId'", sql);
            // Le socle ne migre aucune table : aucun appel de la fonction hors de sa définition.
            Assert.DoesNotContain("SELECT winplus_ensure_public_id(", sql.Replace("--     SELECT winplus_ensure_public_id(", ""));
            foreach (var interdit in new[] { "DROP ", "TRUNCATE", "DELETE FROM", "RENAME" })
                Assert.DoesNotContain(interdit, sql, StringComparison.OrdinalIgnoreCase);
        }
    }
}
