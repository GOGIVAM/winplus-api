using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Lectures groupées des listes de discussions (groupes, conversations, support) : une requête pour toute la
    /// liste au lieu de deux ou trois par élément. Deux vérifications :
    ///  - chaque requête se traduit en SQL PostgreSQL (la base en mémoire accepte des requêtes que PostgreSQL refuserait) ;
    ///  - les résultats sont ceux de l'ancien calcul, élément par élément.
    /// </summary>
    public class LecturesGroupeesTests
    {
        private static readonly List<int> Ids = new() { 1, 2, 3 };
        private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

        /// <summary>Contexte Npgsql sans serveur : sert seulement à produire le SQL (aucune connexion ouverte).</summary>
        private static ApplicationDbContext Postgres() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseNpgsql("Host=localhost;Database=x")
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options);

        [Fact]
        public void Chaque_lecture_groupee_se_traduit_en_SQL_PostgreSQL()
        {
            using var db = Postgres();
            var requetes = new Dictionary<string, string>
            {
                ["DernierMessageParGroupe"] = LecturesGroupees.DernierMessageParGroupe(db, Ids).ToQueryString(),
                ["MembresParGroupe"] = LecturesGroupees.MembresParGroupe(db, Ids).ToQueryString(),
                ["DernierMessageParCorrespondant"] = LecturesGroupees.DernierMessageParCorrespondant(db, 9, Ids, T0).ToQueryString(),
                ["NonLusParExpediteur"] = LecturesGroupees.NonLusParExpediteur(db, 9, Ids).ToQueryString(),
                ["DernierMessageSupport"] = LecturesGroupees.DernierMessageSupport(db, new List<int> { 7 }, Ids).ToQueryString(),
                ["NonLusSupport"] = LecturesGroupees.NonLusSupport(db, new List<int> { 7 }, Ids).ToQueryString(),
                ["ConsultationsParEpreuve"] = LecturesGroupees.ConsultationsParEpreuve(db, Ids).ToQueryString(),
                ["StatsParRevision"] = LecturesGroupees.StatsParRevision(db, Ids).ToQueryString(),
            };
            foreach (var (nom, sql) in requetes)
            {
                Assert.True(sql.Contains("SELECT", StringComparison.OrdinalIgnoreCase), nom);
                // Une seule instruction SQL pour toute la liste.
                Assert.True(sql.Split(';').Count(s => s.Contains("SELECT", StringComparison.OrdinalIgnoreCase)) == 1, nom);
            }
        }

        private static DirectMessage Dm(int de, int a, int minutes, bool lu = true, bool supprime = false, DateTime? programme = null, string? texte = null) => new()
        {
            FromUserId = de, ToUserId = a, Content = texte ?? $"{de}>{a}@{minutes}", CreatedAt = T0.AddMinutes(minutes),
            IsRead = lu, IsDeleted = supprime, ScheduledSendAt = programme,
        };

        [Fact]
        public async Task Groupes_dernier_message_non_supprime_et_nombre_de_membres()
        {
            using var db = TestApplicationDbContext.Create();
            db.ChatGroupMessages.AddRange(
                new ChatGroupMessage { ChatGroupId = 1, SenderId = 5, Content = "ancien", CreatedAt = T0 },
                new ChatGroupMessage { ChatGroupId = 1, SenderId = 5, Content = "récent", CreatedAt = T0.AddMinutes(5) },
                new ChatGroupMessage { ChatGroupId = 1, SenderId = 5, Content = "supprimé", CreatedAt = T0.AddMinutes(9), IsDeleted = true },
                new ChatGroupMessage { ChatGroupId = 2, SenderId = 6, Content = "seul", CreatedAt = T0.AddMinutes(1) },
                new ChatGroupMessage { ChatGroupId = 4, SenderId = 6, Content = "hors liste", CreatedAt = T0.AddMinutes(20) });
            db.ChatGroupMembers.AddRange(
                new ChatGroupMember { ChatGroupId = 1, UserId = 5 }, new ChatGroupMember { ChatGroupId = 1, UserId = 6 },
                new ChatGroupMember { ChatGroupId = 2, UserId = 6 }, new ChatGroupMember { ChatGroupId = 4, UserId = 6 });
            await db.SaveChangesAsync();

            var derniers = await LecturesGroupees.DernierMessageParGroupe(db, Ids).ToDictionaryAsync(m => m.ChatGroupId);
            Assert.Equal(new[] { 1, 2 }, derniers.Keys.OrderBy(k => k));
            Assert.Equal("récent", derniers[1].Content);
            Assert.Equal("seul", derniers[2].Content);

            var membres = await LecturesGroupees.MembresParGroupe(db, Ids).ToDictionaryAsync(c => c.Key, c => c.Value);
            Assert.Equal(2, membres[1]);
            Assert.Equal(1, membres[2]);
            Assert.False(membres.ContainsKey(3));
            Assert.False(membres.ContainsKey(4));
        }

        [Fact]
        public async Task Conversations_identiques_au_calcul_par_correspondant()
        {
            const int me = 9;
            var now = T0.AddMinutes(30);
            using var db = TestApplicationDbContext.Create();
            db.DirectMessages.AddRange(
                Dm(me, 1, 1), Dm(1, me, 2, lu: false), Dm(1, me, 3, lu: false),
                Dm(2, me, 4), Dm(me, 2, 5, supprime: true),                         // le plus récent est supprimé
                Dm(3, me, 6), Dm(3, me, 7, programme: now.AddHours(1)),             // programmé par l'autre, pas encore envoyé
                Dm(me, 3, 8, programme: now.AddHours(1)),                           // programmé par moi : visible pour moi
                Dm(1, 2, 40), Dm(4, me, 50, lu: false));                            // hors conversation, hors liste
            await db.SaveChangesAsync();

            var derniers = await LecturesGroupees.DernierMessageParCorrespondant(db, me, Ids, now)
                .ToDictionaryAsync(m => m.FromUserId == me ? m.ToUserId : m.FromUserId);
            var nonLus = await LecturesGroupees.NonLusParExpediteur(db, me, Ids).ToDictionaryAsync(c => c.Key, c => c.Value);

            foreach (var pid in Ids)
            {
                // Ancien calcul, élément par élément.
                var attendu = await db.DirectMessages
                    .Where(m => (m.FromUserId == me && m.ToUserId == pid) || (m.FromUserId == pid && m.ToUserId == me))
                    .Where(m => !m.IsDeleted && (m.ScheduledSendAt == null || m.ScheduledSendAt <= now || m.FromUserId == me))
                    .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync();
                var nonLusAttendus = await db.DirectMessages.CountAsync(m => m.FromUserId == pid && m.ToUserId == me && !m.IsRead);

                Assert.Equal(attendu?.Id, derniers.GetValueOrDefault(pid)?.Id);
                Assert.Equal(nonLusAttendus, nonLus.GetValueOrDefault(pid));
            }
            Assert.Equal($"{me}>3@8", derniers[3].Content);
            Assert.Equal(2, nonLus[1]);
            Assert.False(derniers.ContainsKey(4));
        }

        [Fact]
        public async Task Revisions_inscrits_et_progression_moyenne_des_seules_inscriptions_terminees()
        {
            using var db = TestApplicationDbContext.Create();
            db.RevisionEnrollments.AddRange(
                new RevisionEnrollment { RevisionId = 1, UserId = 10, Status = "Completed", ScoreImprovement = 4m },
                new RevisionEnrollment { RevisionId = 1, UserId = 11, Status = "Completed", ScoreImprovement = 2m },
                new RevisionEnrollment { RevisionId = 1, UserId = 12, Status = "Completed" },                        // sans gain mesuré
                new RevisionEnrollment { RevisionId = 1, UserId = 13, Status = "Assigned", ScoreImprovement = 20m }, // pas terminée
                new RevisionEnrollment { RevisionId = 2, UserId = 10, Status = "Assigned" },
                new RevisionEnrollment { RevisionId = 4, UserId = 10, Status = "Completed", ScoreImprovement = 9m }); // hors liste
            await db.SaveChangesAsync();

            var stats = await LecturesGroupees.StatsParRevision(db, Ids).ToDictionaryAsync(s => s.RevisionId);
            Assert.Equal(4, stats[1].Inscrits);
            Assert.Equal(3.0, stats[1].ProgressionMoyenne);
            Assert.Equal(1, stats[2].Inscrits);
            Assert.Null(stats[2].ProgressionMoyenne);
            Assert.False(stats.ContainsKey(3));
            Assert.False(stats.ContainsKey(4));
        }

        [Fact]
        public async Task Support_identique_au_calcul_par_utilisateur()
        {
            var admins = new List<int> { 7, 8 };
            using var db = TestApplicationDbContext.Create();
            db.DirectMessages.AddRange(
                Dm(1, 7, 1, lu: false), Dm(8, 1, 2), Dm(1, 8, 3, lu: false),
                Dm(2, 7, 4), Dm(7, 2, 5),
                Dm(7, 8, 6),                       // entre deux admins : hors support
                Dm(1, 2, 9), Dm(5, 7, 10));        // entre utilisateurs ; utilisateur hors liste
            await db.SaveChangesAsync();

            var derniers = await LecturesGroupees.DernierMessageSupport(db, admins, Ids)
                .ToDictionaryAsync(m => admins.Contains(m.ToUserId) ? m.FromUserId : m.ToUserId);
            var nonLus = await LecturesGroupees.NonLusSupport(db, admins, Ids).ToDictionaryAsync(c => c.Key, c => c.Value);

            foreach (var uid in Ids)
            {
                var attendu = await db.DirectMessages
                    .Where(m => (admins.Contains(m.ToUserId) && m.FromUserId == uid) || (admins.Contains(m.FromUserId) && m.ToUserId == uid))
                    .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync();
                var nonLusAttendus = await db.DirectMessages.CountAsync(m => admins.Contains(m.ToUserId) && m.FromUserId == uid && !m.IsRead);
                Assert.Equal(attendu?.Id, derniers.GetValueOrDefault(uid)?.Id);
                Assert.Equal(nonLusAttendus, nonLus.GetValueOrDefault(uid));
            }
            Assert.Equal("1>8@3", derniers[1].Content);
            Assert.Equal("7>2@5", derniers[2].Content);
            Assert.Equal(2, nonLus[1]);
            Assert.False(derniers.ContainsKey(3));
        }
    }
}
