using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Services.TempsReel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Entretien de vérification des répétiteurs dans la visio WinPlus (30/11/2026) : plus de lien externe ;
    /// salle « winplus-entretien-{id}-{clé aléatoire} », ouverte au seul répétiteur convoqué (participant) et à
    /// l'agent ou un administrateur (modérateur), 15 min avant le début jusqu'à 30 min après la fin prévue ;
    /// nouvelle clé à chaque planification, clé vidée à l'annulation et à la clôture ; jamais d'enregistrement.
    /// </summary>
    public class VisioEntretienTests
    {
        private const int Tutor = 501, Agent = 502, OtherAdmin = 503, Stranger = 504, OtherTeacher = 505;

        private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Visio:AppSecret"] = "secret-de-test-visio-entretien-32-octets!",
            ["Visio:Domain"] = "visio.example",
            ["Visio:AppId"] = "winplus",
        }).Build();

        private static async Task<(TestApplicationDbContext Db, int InterviewId)> SeedAsync(DateTime scheduledAt, string status = "scheduled",
            string format = "video", string? roomKey = "0123456789abcdef0123456789abcdef", int duration = 45)
        {
            var db = TestApplicationDbContext.Create();
            User U(int id, string role) => new() { Id = id, Email = $"u{id}@it.local", Role = role, IsActive = true, FirstName = $"Prénom{id}", LastName = "IT" };
            db.Users.AddRange(U(Tutor, "teacher"), U(Agent, "admin"), U(OtherAdmin, "admin"), U(Stranger, "student"), U(OtherTeacher, "teacher"));
            var profile = new TutorProfile { UserId = Tutor };
            db.TutorProfiles.Add(profile);
            await db.SaveChangesAsync();
            var i = new TutorVerificationInterview
            {
                TutorProfileId = profile.Id, Format = format, Status = status, ScheduledAt = scheduledAt, DurationMinutes = duration,
                RoomKey = roomKey, AgentUserId = Agent,
            };
            db.TutorVerificationInterviews.Add(i);
            await db.SaveChangesAsync();
            return (db, i.Id);
        }

        private static VisioController Controller(ApplicationDbContext db, int userId, string role, bool superAdmin = false)
        {
            var claims = new List<Claim> { new("user_id", userId.ToString()), new(ClaimTypes.Role, role) };
            if (superAdmin) claims.Add(new Claim(Backend.Extensions.SuperAdmin.ClaimType, "true"));
            var c = new VisioController(db, Config, Mock.Of<IStorageService>(), Mock.Of<ITempsReel>(), NullLogger<VisioController>.Instance);
            c.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")),
                },
            };
            return c;
        }

        private static JsonElement Data(IActionResult r)
        {
            var ok = Assert.IsType<OkObjectResult>(r);
            return JsonDocument.Parse(JsonSerializer.Serialize(ok.Value)).RootElement.GetProperty("data");
        }

        private static JsonElement JwtPayload(string jwt) =>
            JsonDocument.Parse(Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Decode(jwt.Split('.')[1])).RootElement;

        [Fact]
        public async Task Le_repetiteur_convoque_entre_comme_participant_dans_une_salle_imprevisible_sans_enregistrement()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            var d = Data(await Controller(db, Tutor, "teacher").Jeton("entretien", (id).ToString()));
            Assert.Equal($"winplus-entretien-{id}-0123456789abcdef0123456789abcdef", d.GetProperty("salle").GetString());
            Assert.False(d.GetProperty("moderateur").GetBoolean());
            Assert.False(d.GetProperty("enregistrable").GetBoolean());
            var payload = JwtPayload(d.GetProperty("jeton").GetString()!);
            Assert.Equal(d.GetProperty("salle").GetString(), payload.GetProperty("room").GetString());
            Assert.False(payload.GetProperty("context").GetProperty("user").GetProperty("moderator").GetBoolean());
        }

        [Fact]
        public async Task Le_jeton_expire_trente_minutes_apres_la_fin_prevue()
        {
            var debut = DateTime.UtcNow.AddMinutes(5);
            var (db, id) = await SeedAsync(debut, duration: 60);
            var d = Data(await Controller(db, Tutor, "teacher").Jeton("entretien", (id).ToString()));
            var exp = DateTimeOffset.FromUnixTimeSeconds(JwtPayload(d.GetProperty("jeton").GetString()!).GetProperty("exp").GetInt64()).UtcDateTime;
            Assert.InRange(exp, debut.AddMinutes(90).AddSeconds(-2), debut.AddMinutes(90).AddSeconds(2));
        }

        [Fact]
        public async Task Seul_l_agent_en_charge_anime_un_autre_administrateur_n_entre_pas_le_superadministrateur_si()
        {
            // Lot B de la visio (08/12/2026) : plus de « tout administrateur » ; voie de secours : superadministrateur.
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            Assert.True(Data(await Controller(db, Agent, "admin").Jeton("entretien", (id).ToString())).GetProperty("moderateur").GetBoolean());
            Assert.IsType<NotFoundObjectResult>(await Controller(db, OtherAdmin, "admin").Jeton("entretien", (id).ToString()));
            Assert.True(Data(await Controller(db, OtherAdmin, "admin", superAdmin: true).Jeton("entretien", (id).ToString())).GetProperty("moderateur").GetBoolean());
        }

        [Fact]
        public async Task Personne_d_autre_n_entre_et_l_existence_n_est_pas_revelee()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            Assert.IsType<NotFoundObjectResult>(await Controller(db, Stranger, "student").Jeton("entretien", (id).ToString()));
            Assert.IsType<NotFoundObjectResult>(await Controller(db, OtherTeacher, "teacher").Jeton("entretien", (id).ToString()));
            Assert.IsType<NotFoundObjectResult>(await Controller(db, Tutor, "teacher").Jeton("entretien", (id + 1000).ToString()));
        }

        [Theory]
        [InlineData("cancelled", "video", true)]
        [InlineData("passed", "video", true)]
        [InlineData("requested", "video", true)]
        [InlineData("scheduled", "in_person", true)]
        [InlineData("scheduled", "video", false)] // clé vidée (ancien entretien à lien externe, ou salle fermée)
        public async Task Entretien_annule_termine_non_planifie_en_presentiel_ou_sans_cle_pas_de_salle(string status, string format, bool withKey)
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5), status, format, withKey ? "0123456789abcdef0123456789abcdef" : null);
            Assert.IsType<NotFoundObjectResult>(await Controller(db, Tutor, "teacher").Jeton("entretien", (id).ToString()));
            Assert.IsType<NotFoundObjectResult>(await Controller(db, Agent, "admin").Jeton("entretien", (id).ToString()));
        }

        [Fact]
        public async Task La_salle_ouvre_quinze_minutes_avant_et_ferme_trente_minutes_apres_la_fin()
        {
            var (tot, idTot) = await SeedAsync(DateTime.UtcNow.AddMinutes(20));
            var tropTot = Assert.IsType<ConflictObjectResult>(await Controller(tot, Tutor, "teacher").Jeton("entretien", (idTot).ToString()));
            Assert.Contains("pas_encore", JsonSerializer.Serialize(tropTot.Value));

            var (juste, idJuste) = await SeedAsync(DateTime.UtcNow.AddMinutes(14));
            Assert.IsType<OkObjectResult>(await Controller(juste, Tutor, "teacher").Jeton("entretien", (idJuste).ToString()));

            var (fini, idFini) = await SeedAsync(DateTime.UtcNow.AddMinutes(-80), duration: 45);
            var tard = Assert.IsType<ConflictObjectResult>(await Controller(fini, Tutor, "teacher").Jeton("entretien", (idFini).ToString()));
            Assert.Contains("terminee", JsonSerializer.Serialize(tard.Value));
        }

        [Fact]
        public async Task Un_entretien_ne_peut_pas_etre_enregistre()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            var depot = await Controller(db, Agent, "admin").PreparerDepot(new VisioController.DepotRequest
            {
                Type = "entretien", Id = id, FileName = "e.webm", ContentType = "video/webm", SizeBytes = 1000,
            });
            Assert.IsType<BadRequestObjectResult>(depot);
            var ajout = await Controller(db, Agent, "admin").AjouterEnregistrement(new VisioController.EnregistrementRequest
            {
                Type = "entretien", Id = id, Cle = $"private/visio/entretien-{id}/x.webm", FileName = "x.webm",
            });
            Assert.IsType<BadRequestObjectResult>(ajout);
        }

        [Fact]
        public async Task Mes_cours_liste_l_entretien_pour_le_repetiteur_et_l_agent()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            var tuteur = Assert.IsType<OkObjectResult>(await Controller(db, Tutor, "teacher").MesCours());
            var json = JsonSerializer.Serialize(tuteur.Value);
            Assert.Contains("\"type\":\"entretien\"", json);
            Assert.Contains("\"role\":\"participant\"", json);
            var agent = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await Controller(db, Agent, "admin").MesCours()).Value);
            Assert.Contains("\"role\":\"animateur\"", agent);
            var autre = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await Controller(db, Stranger, "student").MesCours()).Value);
            Assert.DoesNotContain("entretien", autre);
        }

        // ───────────────────────── Planification (service) ─────────────────────────

        private static TutorVerificationService Service(ApplicationDbContext db) =>
            new(db, new InMemoryPrivateFileStore(), Mock.Of<INtfyService>(), NullLogger<TutorVerificationService>.Instance, Config);

        [Fact]
        public async Task Planifier_en_visio_ne_demande_plus_de_lien_et_tire_une_cle_neuve_a_chaque_fois()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow, status: "requested", roomKey: null);
            var dto = await Service(db).ScheduleInterviewAsync(Agent, id,
                new ScheduleInterviewDto { ScheduledAt = DateTime.UtcNow.AddDays(1), MeetingUrl = "https://meet.example/ignore" });
            Assert.Null(dto.MeetingUrl);
            Assert.Equal($"/visio/entretien/{db.TutorVerificationInterviews.Single(x => x.Id == id).PublicId}", dto.VisioPath);
            Assert.Equal(TutorVerificationService.DefaultInterviewMinutes, dto.DurationMinutes);
            var cle1 = (await db.TutorVerificationInterviews.AsNoTracking().SingleAsync(x => x.Id == id)).RoomKey;
            Assert.Matches("^[0-9a-f]{32}$", cle1!);

            await Service(db).ScheduleInterviewAsync(Agent, id, new ScheduleInterviewDto { ScheduledAt = DateTime.UtcNow.AddDays(2), DurationMinutes = 60 });
            var apres = await db.TutorVerificationInterviews.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.NotEqual(cle1, apres.RoomKey);
            Assert.Equal(60, apres.DurationMinutes);
        }

        [Theory]
        [InlineData(10)]
        [InlineData(121)]
        public async Task Une_duree_hors_bornes_est_refusee(int minutes)
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow, status: "requested", roomKey: null);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Service(db).ScheduleInterviewAsync(Agent, id,
                new ScheduleInterviewDto { ScheduledAt = DateTime.UtcNow.AddDays(1), DurationMinutes = minutes }));
        }

        [Fact]
        public async Task Annulation_par_le_repetiteur_et_cloture_ferment_la_salle()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            await Service(db).CancelInterviewAsync(Tutor, id);
            Assert.Null((await db.TutorVerificationInterviews.AsNoTracking().SingleAsync(x => x.Id == id)).RoomKey);

            var (db2, id2) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            await Service(db2).CompleteInterviewAsync(Agent, id2, new CompleteInterviewDto { Outcome = "no_show", Reason = "Absent à l'heure prévue." });
            Assert.Null((await db2.TutorVerificationInterviews.AsNoTracking().SingleAsync(x => x.Id == id2)).RoomKey);
            Assert.IsType<NotFoundObjectResult>(await Controller(db2, Tutor, "teacher").Jeton("entretien", (id2).ToString()));
        }

        [Fact]
        public async Task Le_repetiteur_voit_le_chemin_de_la_salle_et_plus_aucun_lien_externe()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow, status: "requested", roomKey: null);
            await Service(db).ScheduleInterviewAsync(Agent, id, new ScheduleInterviewDto { ScheduledAt = DateTime.UtcNow.AddDays(1) });
            var statut = await Service(db).GetStatusForTutorAsync(Tutor);
            Assert.Equal($"/visio/entretien/{db.TutorVerificationInterviews.Single(x => x.Id == id).PublicId}", statut.LatestInterview!.VisioPath);
            Assert.Null(statut.LatestInterview.MeetingUrl);
        }
    }
}
