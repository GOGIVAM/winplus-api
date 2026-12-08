using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Services.TempsReel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Visio, lot B (robustesse et sécurité, 08/12/2026) : présence comptée seulement quand la salle est ouverte,
    /// droit d'enregistrer porté par le jeton (animateur d'une séance enregistrable), « mes cours » aligné sur ce
    /// que la salle accepte (tutorat en litige retiré, inscription non valide retirée, enregistrements comptés
    /// par tutorat).
    /// </summary>
    public class VisioRobustesseTests
    {
        private const int Prof = 601, Eleve = 602, Tuteur = 603, Autre = 604;

        private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Visio:AppSecret"] = "secret-de-test-visio-robustesse-32-octets",
            ["Visio:Domain"] = "visio.example",
        }).Build();

        private static TestApplicationDbContext Base()
        {
            var db = TestApplicationDbContext.Create();
            User U(int id, string role) => new() { Id = id, Email = $"u{id}@it.local", Role = role, IsActive = true, FirstName = $"P{id}", LastName = "IT" };
            db.Users.AddRange(U(Prof, "teacher"), U(Eleve, "student"), U(Tuteur, "teacher"), U(Autre, "student"));
            db.TutorProfiles.Add(new TutorProfile { Id = 1, UserId = Tuteur });
            db.SaveChanges();
            return db;
        }

        private static Session Seance(TestApplicationDbContext db, int id, DateTime debut, string inscription = "paid")
        {
            var s = new Session { Id = id, Title = $"Live {id}", Type = "live", Status = "scheduled", CreatedBy = Prof, StartDate = debut, EndDate = debut.AddHours(1) };
            db.Sessions.Add(s);
            db.SessionEnrollments.Add(new SessionEnrollment { SessionId = id, StudentId = Eleve, PaymentStatus = inscription });
            db.SaveChanges();
            return s;
        }

        private static TutorBooking Tutorat(TestApplicationDbContext db, int id, string statut, DateTime jour)
        {
            var b = new TutorBooking
            {
                Id = id, TutorProfileId = 1, StudentUserId = Eleve, PayerUserId = Eleve, Mode = "online", Status = statut,
                SessionDate = DateOnly.FromDateTime(jour), StartTime = new TimeSpan(10, 0, 0), EndTime = new TimeSpan(11, 0, 0), PriceXaf = 5000,
            };
            db.TutorBookings.Add(b);
            db.SaveChanges();
            return b;
        }

        private static VisioController Ctl(ApplicationDbContext db, int userId, string role = "student")
        {
            var c = new VisioController(db, Config, Mock.Of<IStorageService>(), Mock.Of<ITempsReel>(), NullLogger<VisioController>.Instance);
            c.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", userId.ToString()), new Claim(ClaimTypes.Role, role) }, "test")),
                },
            };
            return c;
        }

        private static JsonElement Data(IActionResult r) =>
            JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(r).Value)).RootElement.GetProperty("data");

        private static JsonElement Features(IActionResult r) =>
            JsonDocument.Parse(Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Decode(Data(r).GetProperty("jeton").GetString()!.Split('.')[1]))
                .RootElement.GetProperty("context").GetProperty("features");

        [Fact]
        public async Task Presence_refusee_hors_de_la_fenetre_d_ouverture_comptee_dedans()
        {
            var db = Base();
            Seance(db, 10, DateTime.UtcNow.AddHours(3));          // la salle ouvre dans 2 h 30
            Seance(db, 11, DateTime.UtcNow.AddHours(-4));         // terminée depuis 3 h
            Seance(db, 12, DateTime.UtcNow.AddMinutes(10));       // salle ouverte

            foreach (var id in new[] { 10, 11 })
            {
                var r = Assert.IsType<ConflictObjectResult>(await Ctl(db, Eleve).Presence(new VisioController.PresenceRequest { Type = "seance", Id = id, Evenement = "arrivee" }));
                Assert.Contains("hors_fenetre", JsonSerializer.Serialize(r.Value));
            }
            Assert.Empty(db.VisioPresences.Where(p => p.RefId == 10 || p.RefId == 11));

            var ok = Data(await Ctl(db, Eleve).Presence(new VisioController.PresenceRequest { Type = "seance", Id = 12, Evenement = "arrivee" }));
            Assert.True(ok.GetProperty("presenceId").GetInt32() > 0);
            Assert.Single(db.VisioPresences.Where(p => p.RefId == 12 && p.UserId == Eleve));
        }

        [Fact]
        public async Task Depart_apres_la_fermeture_accepte_et_date_a_la_fermeture_presence_toujours_refusee()
        {
            var db = Base();
            var s = Seance(db, 13, DateTime.UtcNow.AddHours(-4));  // terminée depuis 3 h
            var arrivee = s.StartDate.AddMinutes(5);
            var p = new VisioPresence { Type = "seance", RefId = 13, UserId = Eleve, JoinedAt = arrivee, LastSeenAt = arrivee };
            db.VisioPresences.Add(p);
            db.SaveChanges();

            Assert.IsType<ConflictObjectResult>(await Ctl(db, Eleve).Presence(new VisioController.PresenceRequest { Type = "seance", Id = 13, Evenement = "present", PresenceId = p.Id }));

            Data(await Ctl(db, Eleve).Presence(new VisioController.PresenceRequest { Type = "seance", Id = 13, Evenement = "depart", PresenceId = p.Id }));
            var apres = db.VisioPresences.Single(x => x.Id == p.Id);
            Assert.NotNull(apres.LeftAt);
            Assert.True(apres.LeftAt >= s.EndDate && apres.LeftAt < DateTime.UtcNow.AddHours(-1)); // fermeture, pas l'heure du signal
            Assert.Equal(apres.LeftAt, apres.LastSeenAt);
        }

        [Fact]
        public async Task Salle_et_enregistrements_ouverts_par_identifiant_public_l_entier_reste_accepte()
        {
            var db = Base();
            var s = Seance(db, 30, DateTime.UtcNow.AddMinutes(10));
            var b = Tutorat(db, 31, "confirmed", DateTime.UtcNow);

            var parUuid = Data(await Ctl(db, Eleve).Jeton("seance", s.PublicId.ToString()));
            Assert.Equal(30, parUuid.GetProperty("id").GetInt32());
            Assert.Equal(30, Data(await Ctl(db, Eleve).Jeton("seance", "30")).GetProperty("id").GetInt32());
            Assert.Equal(31, Data(await Ctl(db, Eleve).Enregistrements("tutorat", b.PublicId.ToString("N"))).GetProperty("id").GetInt32());

            // Uuid inconnu, uuid d'un autre type, texte quelconque : introuvable, comme un entier inconnu.
            Assert.IsType<NotFoundObjectResult>(await Ctl(db, Eleve).Jeton("seance", Guid.NewGuid().ToString()));
            Assert.IsType<NotFoundObjectResult>(await Ctl(db, Eleve).Jeton("tutorat", s.PublicId.ToString()));
            Assert.IsType<NotFoundObjectResult>(await Ctl(db, Eleve).Jeton("seance", "abc"));
            // L'identifiant public ne contourne pas le contrôle d'accès.
            Assert.IsType<NotFoundObjectResult>(await Ctl(db, Autre).Jeton("seance", s.PublicId.ToString()));

            var mes = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await Ctl(db, Eleve).MesCours()).Value);
            Assert.Contains(s.PublicId.ToString(), mes);
            Assert.Contains(b.PublicId.ToString(), mes);
        }

        [Fact]
        public async Task Seul_l_animateur_d_une_seance_enregistrable_peut_enregistrer_d_apres_son_jeton()
        {
            var db = Base();
            Seance(db, 20, DateTime.UtcNow.AddMinutes(10));
            var prof = Features(await Ctl(db, Prof, "teacher").Jeton("seance", (20).ToString()));
            Assert.Equal("true", prof.GetProperty("recording").GetString());
            Assert.Equal("false", prof.GetProperty("livestreaming").GetString());
            var eleve = Features(await Ctl(db, Eleve).Jeton("seance", (20).ToString()));
            Assert.Equal("false", eleve.GetProperty("recording").GetString());
            Assert.Equal("false", eleve.GetProperty("transcription").GetString());
        }

        [Fact]
        public async Task Mes_cours_sans_tutorat_en_litige_ni_inscription_non_valide_enregistrements_comptes_par_tutorat()
        {
            var db = Base();
            var jour = DateTime.UtcNow.AddDays(-2);
            Tutorat(db, 30, "completed", jour);
            Tutorat(db, 31, "disputed", jour);
            Seance(db, 40, DateTime.UtcNow.AddDays(1), inscription: "pending");
            Seance(db, 41, DateTime.UtcNow.AddDays(1), inscription: "failed");
            // Enregistrement d'un tutorat qui n'est pas celui de l'élève : il ne doit compter nulle part.
            db.VisioEnregistrements.AddRange(
                new VisioEnregistrement { Type = "tutorat", RefId = 30, UploadedByUserId = Tuteur, StorageKey = "k1" },
                new VisioEnregistrement { Type = "tutorat", RefId = 999, UploadedByUserId = Tuteur, StorageKey = "k2" });
            db.SaveChanges();

            var liste = Data(await Ctl(db, Eleve).MesCours()).EnumerateArray().ToList();
            string Cle(JsonElement x) => $"{x.GetProperty("type").GetString()}-{x.GetProperty("id").GetInt32()}";
            Assert.Equal(new[] { "seance-40", "tutorat-30" }, liste.Select(Cle).OrderBy(x => x).ToArray());

            var attente = liste.Single(x => Cle(x) == "seance-40");
            Assert.True(attente.GetProperty("enAttentePaiement").GetBoolean());
            Assert.Equal(1, liste.Single(x => Cle(x) == "tutorat-30").GetProperty("enregistrements").GetInt32());
        }
    }
}
