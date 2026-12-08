using System;
using System.Collections.Generic;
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
    /// Rendez-vous parent-professeur en visio dans la visio WinPlus (30/11/2026) : salle « rdv » privée de l'enseignant
    /// (modérateur) et du parent (participant), ni l'enfant ni personne d'autre ; nom de salle dérivé du secret
    /// (imprévisible, propre à chaque réservation) ; ouverte 15 min avant, fermée 30 min après ; jamais enregistrée ;
    /// rendez-vous sur place, au téléphone, annulés ou au créneau retiré : pas de salle.
    /// </summary>
    public class VisioRendezVousTests
    {
        private const int Teacher = 601, Parent = 602, Child = 603, OtherTeacher = 604, Stranger = 605;
        private const string Secret = "secret-de-test-visio-rdv-32-octets-min!";

        private static readonly IConfiguration Config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Visio:AppSecret"] = Secret, ["Visio:Domain"] = "visio.example", ["Visio:AppId"] = "winplus",
        }).Build();

        private static async Task<(TestApplicationDbContext Db, int MeetingId)> SeedAsync(DateTime startsAt, string mode = "visio",
            string status = "booked", bool slotDeleted = false, int duration = 15)
        {
            var db = TestApplicationDbContext.Create();
            User U(int id, string role, string first) => new() { Id = id, Email = $"u{id}@it.local", Role = role, IsActive = true, FirstName = first, LastName = "IT" };
            db.Users.AddRange(U(Teacher, "teacher", "Prof"), U(Parent, "parent", "Papa"), U(Child, "student", "Lina"),
                U(OtherTeacher, "teacher", "Autre"), U(Stranger, "student", "Intrus"));
            var slot = new TeacherMeetingSlot { TeacherUserId = Teacher, StartsAt = startsAt, DurationMinutes = duration, Mode = mode, IsDeleted = slotDeleted };
            db.TeacherMeetingSlots.Add(slot);
            await db.SaveChangesAsync();
            var m = new ParentTeacherMeeting
            {
                SlotId = slot.Id, TeacherUserId = Teacher, ParentUserId = Parent, ChildUserId = Child, Status = status,
                CreatedAt = new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc),
            };
            db.ParentTeacherMeetings.Add(m);
            await db.SaveChangesAsync();
            return (db, m.Id);
        }

        private static ClaimsPrincipal As(int id, string role) =>
            new(new ClaimsIdentity(new[] { new Claim("user_id", id.ToString()), new Claim(ClaimTypes.Role, role), new Claim("role", role) }, "test"));

        private static VisioController Visio(ApplicationDbContext db, int id, string role) => new(db, Config, Mock.Of<IStorageService>(),
            Mock.Of<ITempsReel>(), NullLogger<VisioController>.Instance)
        { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = As(id, role) } } };

        private static JsonElement Data(IActionResult r) =>
            JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(r).Value)).RootElement.GetProperty("data");

        [Fact]
        public async Task L_enseignant_anime_le_parent_participe_dans_une_salle_imprevisible()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            var prof = Data(await Visio(db, Teacher, "teacher").Jeton("rdv", (id).ToString()));
            var parent = Data(await Visio(db, Parent, "parent").Jeton("rdv", (id).ToString()));
            Assert.True(prof.GetProperty("moderateur").GetBoolean());
            Assert.False(parent.GetProperty("moderateur").GetBoolean());
            Assert.False(parent.GetProperty("enregistrable").GetBoolean());
            var salle = parent.GetProperty("salle").GetString()!;
            Assert.Equal(prof.GetProperty("salle").GetString(), salle);
            Assert.Matches($"^winplus-rdv-{id}-[0-9a-f]{{24}}$", salle);
            Assert.Equal(VisioController.SalleRendezVous(Secret, id, new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)), salle);
            // Sans le secret, la salle ne se devine pas ; une autre réservation a une autre salle.
            Assert.NotEqual(salle, VisioController.SalleRendezVous("autre-secret", id, new DateTime(2026, 11, 30, 10, 0, 0, DateTimeKind.Utc)));
            Assert.NotEqual(salle, VisioController.SalleRendezVous(Secret, id, new DateTime(2026, 11, 30, 10, 0, 1, DateTimeKind.Utc)));
        }

        [Theory]
        [InlineData(Child, "student")]
        [InlineData(OtherTeacher, "teacher")]
        [InlineData(Stranger, "student")]
        [InlineData(Stranger, "admin")]
        public async Task Ni_l_enfant_ni_un_tiers_n_entrent(int user, string role)
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            Assert.IsType<NotFoundObjectResult>(await Visio(db, user, role).Jeton("rdv", (id).ToString()));
        }

        [Theory]
        [InlineData("presentiel", "booked", false)]
        [InlineData("telephone", "booked", false)]
        [InlineData("visio", "cancelled", false)]
        [InlineData("visio", "booked", true)]
        public async Task Sur_place_au_telephone_annule_ou_creneau_retire_pas_de_salle(string mode, string status, bool slotDeleted)
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5), mode, status, slotDeleted);
            Assert.IsType<NotFoundObjectResult>(await Visio(db, Parent, "parent").Jeton("rdv", (id).ToString()));
            Assert.IsType<NotFoundObjectResult>(await Visio(db, Teacher, "teacher").Jeton("rdv", (id).ToString()));
        }

        [Fact]
        public async Task Ouverte_quinze_minutes_avant_fermee_trente_minutes_apres()
        {
            var (tot, idTot) = await SeedAsync(DateTime.UtcNow.AddMinutes(20));
            Assert.IsType<ConflictObjectResult>(await Visio(tot, Parent, "parent").Jeton("rdv", (idTot).ToString()));
            var (fini, idFini) = await SeedAsync(DateTime.UtcNow.AddMinutes(-50), duration: 15);
            Assert.IsType<ConflictObjectResult>(await Visio(fini, Parent, "parent").Jeton("rdv", (idFini).ToString()));
        }

        [Fact]
        public async Task Jamais_enregistre()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            Assert.IsType<BadRequestObjectResult>(await Visio(db, Teacher, "teacher").PreparerDepot(new VisioController.DepotRequest
            {
                Type = "rdv", Id = id, FileName = "r.webm", ContentType = "video/webm", SizeBytes = 1000,
            }));
        }

        [Fact]
        public async Task Mes_cours_et_mes_rendez_vous_donnent_la_salle_aux_deux_seulement()
        {
            var (db, id) = await SeedAsync(DateTime.UtcNow.AddMinutes(5));
            var prof = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await Visio(db, Teacher, "teacher").MesCours()).Value);
            Assert.Contains("\"type\":\"rdv\"", prof);
            Assert.Contains("\"role\":\"animateur\"", prof);
            var parent = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await Visio(db, Parent, "parent").MesCours()).Value);
            Assert.Contains("\"role\":\"participant\"", parent);
            var enfant = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await Visio(db, Child, "student").MesCours()).Value);
            Assert.DoesNotContain("\"type\":\"rdv\"", enfant);

            var meetings = new ParentTeacherMeetingsController(db, Mock.Of<INtfyService>(), NullLogger<ParentTeacherMeetingsController>.Instance)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = As(Parent, "parent") } } };
            var mine = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await meetings.Mine()).Value);
            Assert.Contains($"\"visioPath\":\"/visio/rdv/{db.ParentTeacherMeetings.Single(x => x.Id == id).PublicId}\"", mine);
        }

        [Fact]
        public async Task Un_rendez_vous_sur_place_n_a_pas_de_salle_dans_mes_rendez_vous()
        {
            var (db, _) = await SeedAsync(DateTime.UtcNow.AddMinutes(5), mode: "presentiel");
            var meetings = new ParentTeacherMeetingsController(db, Mock.Of<INtfyService>(), NullLogger<ParentTeacherMeetingsController>.Instance)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = As(Parent, "parent") } } };
            var mine = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await meetings.Mine()).Value);
            Assert.Contains("\"visioPath\":null", mine);
        }
    }
}
