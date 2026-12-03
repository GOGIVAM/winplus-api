using System;
using System.Linq;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Prépa, lot 3 étape 9 : une session (groupe StudyGroups d'un établissement) vise un examen à une date.
    /// PUT /api/institution/groups/{id}/exam, examen dans la liste des sessions de l'établissement et dans
    /// GET /api/study-groups/me pour les candidats (compte à rebours).
    /// </summary>
    public class PrepaSessionExamTests
    {
        private const int CompteEtab = 1, AutreEtab = 2, Candidat = 3, Concours = 40;

        private static TestApplicationDbContext Db()
        {
            var db = TestApplicationDbContext.Create();
            db.Users.AddRange(
                new User { Id = CompteEtab, Email = "etab@t.l", Role = "institution" },
                new User { Id = AutreEtab, Email = "autre@t.l", Role = "institution" },
                new User { Id = Candidat, Email = "c@t.l", Role = "student" });
            db.StudyGroups.Add(new StudyGroup { Id = 1, OwnerId = CompteEtab, Name = "Session BAC C", JoinCode = "ABCDEFGH", IsActive = true });
            db.StudyGroupMembers.Add(new StudyGroupMember { StudyGroupId = 1, UserId = Candidat });
            db.ConcoursEvents.Add(new ConcoursEvent { Id = Concours, Slug = "ensp", Name = "Concours ENSP", Year = DateTime.UtcNow.Year + 1, IsPublished = true, ExamDate = DateTime.UtcNow.Date.AddDays(60) });
            db.SaveChanges();
            return db;
        }

        private static T Ctl<T>(T ctl, int userId, string role) where T : ControllerBase
        {
            ctl.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("user_id", userId.ToString()), new Claim("role", role) }, "test")),
                },
            };
            return ctl;
        }

        private static InstitutionMobileController Etab(TestApplicationDbContext db, int compte = CompteEtab) =>
            Ctl(new InstitutionMobileController(db, NullLogger<InstitutionMobileController>.Instance, Mock.Of<IHttpClientFactory>()), compte, "institution");

        private static JsonElement Json(IActionResult r) => JsonDocument.Parse(JsonSerializer.Serialize(((ObjectResult)r).Value)).RootElement;
        private static int Statut(IActionResult r) => r is ObjectResult o ? o.StatusCode ?? 200 : r is StatusCodeResult s ? s.StatusCode : 200;

        [Theory]
        [InlineData("bac_c", "BAC_C")]
        [InlineData(" GCE_A ", "GCE_A")]
        [InlineData("concours", "CONCOURS")]
        [InlineData("LICENCE", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void Codes_d_examen(string? saisi, string? attendu) => Assert.Equal(attendu, PrepaExams.Normaliser(saisi));

        [Fact]
        public void Jours_restants_a_la_date_du_jour()
        {
            var jour = new DateTime(2026, 12, 3, 23, 0, 0, DateTimeKind.Utc);
            Assert.Equal(0, PrepaExams.JoursRestants(new DateTime(2026, 12, 3), jour));
            Assert.Equal(185, PrepaExams.JoursRestants(new DateTime(2027, 6, 6), jour));
            Assert.Equal(-2, PrepaExams.JoursRestants(new DateTime(2026, 12, 1), jour));
            Assert.Null(PrepaExams.JoursRestants(null, jour));
        }

        [Fact]
        public async Task Examen_et_date_visibles_par_l_etablissement_et_par_le_candidat()
        {
            using var db = Db();
            var date = DateTime.UtcNow.Date.AddDays(185);
            var r = await Etab(db).SetGroupExam("1", new SetGroupExamRequest("bac_c", date, null));
            Assert.Equal(200, Statut(r));
            var exam = Json(r).GetProperty("exam");
            Assert.Equal("BAC_C", exam.GetProperty("type").GetString());
            Assert.Equal("Baccalauréat C", exam.GetProperty("label").GetString());
            Assert.Equal(185, exam.GetProperty("daysLeft").GetInt32());

            var liste = Json(await Etab(db).GetGroups());
            Assert.Equal(185, liste[0].GetProperty("exam").GetProperty("daysLeft").GetInt32());

            var mesGroupes = Json(await Ctl(new StudyGroupsController(db, NullLogger<StudyGroupsController>.Instance), Candidat, "student").GetMine());
            var e = mesGroupes.GetProperty("data")[0].GetProperty("exam");
            Assert.Equal("BAC_C", e.GetProperty("type").GetString());
            Assert.Equal(185, e.GetProperty("daysLeft").GetInt32());
        }

        [Fact]
        public async Task Concours_du_calendrier_sa_date_sert_par_defaut_et_son_nom_devient_le_libelle()
        {
            using var db = Db();
            var r = await Etab(db).SetGroupExam("1", new SetGroupExamRequest(null, null, Concours));
            Assert.Equal(200, Statut(r));
            var exam = Json(r).GetProperty("exam");
            Assert.Equal("CONCOURS", exam.GetProperty("type").GetString());
            Assert.Equal($"Concours ENSP {DateTime.UtcNow.Year + 1}", exam.GetProperty("label").GetString());
            Assert.Equal(60, exam.GetProperty("daysLeft").GetInt32());
            Assert.Equal(Concours, db.StudyGroups.Single().ConcoursEventId);
        }

        [Fact]
        public async Task Refus_examen_inconnu_date_absente_ou_aberrante_concours_inconnu()
        {
            using var db = Db();
            Assert.Equal(400, Statut(await Etab(db).SetGroupExam("1", new SetGroupExamRequest("LICENCE", DateTime.UtcNow.AddDays(30), null))));
            Assert.Equal(400, Statut(await Etab(db).SetGroupExam("1", new SetGroupExamRequest("BEPC", null, null))));
            Assert.Equal(400, Statut(await Etab(db).SetGroupExam("1", new SetGroupExamRequest("BEPC", DateTime.UtcNow.AddYears(8), null))));
            Assert.Equal(404, Statut(await Etab(db).SetGroupExam("1", new SetGroupExamRequest(null, null, 999))));
            Assert.Null(db.StudyGroups.Single().ExamType);
        }

        [Fact]
        public async Task Seul_l_etablissement_proprietaire_modifie_et_tout_a_null_retire_l_examen()
        {
            using var db = Db();
            Assert.Equal(404, Statut(await Etab(db, AutreEtab).SetGroupExam("1", new SetGroupExamRequest("BEPC", DateTime.UtcNow.AddDays(30), null))));
            await Etab(db).SetGroupExam("1", new SetGroupExamRequest("BEPC", DateTime.UtcNow.AddDays(30), null));
            var r = await Etab(db).SetGroupExam("1", new SetGroupExamRequest(null, null, null));
            Assert.Equal(JsonValueKind.Null, Json(r).GetProperty("exam").ValueKind);
            var g = db.StudyGroups.Single();
            Assert.Null(g.ExamType);
            Assert.Null(g.ExamDate);
        }

        [Fact]
        public async Task Creation_d_une_session_avec_son_examen()
        {
            using var db = Db();
            var r = await Etab(db).CreateGroup(new CreateGroupRequest("Session GCE", "Upper Sixth", null, "GCE_A", DateTime.UtcNow.AddDays(200), null));
            Assert.Equal(200, Statut(r));
            var g = db.StudyGroups.Single(x => x.Name == "Session GCE");
            Assert.Equal("GCE_A", g.ExamType);
            Assert.NotNull(g.ExamDate);
            Assert.Equal(400, Statut(await Etab(db).CreateGroup(new CreateGroupRequest("Session ?", "Tle", null, "XYZ", DateTime.UtcNow.AddDays(30), null))));
        }
    }
}
