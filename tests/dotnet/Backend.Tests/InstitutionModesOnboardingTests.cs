using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Utils;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Trois modes d'établissement et inscription autonome (03/12/2026) : un compte établissement non rattaché crée
/// son établissement (école, prépa ou groupe de tutorat) et y est rattaché, non vérifié ; un établissement du
/// même nom dans la même ville ne se réclame pas ; l'équipe vérifie ; un non vérifié reste hors du réseau.
/// </summary>
public class InstitutionModesOnboardingTests
{
    private static ClaimsPrincipal Principal(int id, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim("sub", id.ToString()),
        new Claim("userId", id.ToString()), new Claim(ClaimTypes.Role, role), new Claim("role", role),
    }, "test"));

    private static (InstitutionOnboardingController Ctrl, TestApplicationDbContext Db, Mock<INtfyService> Ntfy, User User) Setup(string role = "institution")
    {
        var db = TestApplicationDbContext.Create();
        var user = new User { Email = "etab@it.local", Role = role, IsActive = true };
        db.Users.Add(user);
        db.SaveChanges();
        var ntfy = new Mock<INtfyService>();
        var ctrl = new InstitutionOnboardingController(db, ntfy.Object, NullLogger<InstitutionOnboardingController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(user.Id, role) } },
        };
        return (ctrl, db, ntfy, user);
    }

    private static JsonElement Body(IActionResult r) =>
        JsonSerializer.SerializeToElement(((ObjectResult)r).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static InstitutionOnboardingController.OnboardingRequest Req(string type, string? mode, string name = "Groupe Excellence",
        string city = "Douala") =>
        new(type, new List<string> { "secondaire" }, "fr", null, 12, new List<string> { "suivi" }, name, city, "699000000", mode);

    [Theory]
    [InlineData("lycee", "ecole")]
    [InlineData("centre_concours", "prepa")]
    [InlineData("groupe_tutorat", "tutorat")]
    [InlineData("school", "ecole")]
    [InlineData(null, "ecole")]
    public void Mode_deduit_du_type(string? type, string mode) => Assert.Equal(mode, InstitutionModes.ModeOfType(type));

    [Fact]
    public void Mode_enregistre_prioritaire_sur_le_type() =>
        Assert.Equal("tutorat", InstitutionModes.Effective("tutorat", "lycee"));

    [Fact]
    public async Task Inscription_autonome_cree_et_rattache_un_etablissement_non_verifie()
    {
        var (ctrl, db, ntfy, user) = Setup();
        var b = Body(await ctrl.Save(Req("groupe_tutorat", "tutorat")));
        var data = b.GetProperty("data");
        Assert.True(data.GetProperty("attached").GetBoolean());
        Assert.True(data.GetProperty("created").GetBoolean());
        Assert.Equal("tutorat", data.GetProperty("mode").GetString());

        var inst = Assert.Single(db.Institutions);
        Assert.Equal("Groupe Excellence", inst.Name);
        Assert.Equal("tutorat", inst.Mode);
        Assert.Null(inst.VerifiedAt);
        Assert.Equal(user.Id, inst.CreatedByUserId);
        Assert.Equal("etab@it.local", inst.Email);
        Assert.Equal(inst.Id, db.Users.Single(u => u.Id == user.Id).InstitutionId);
        ntfy.Verify(n => n.PublishAdminAsync("Nouvel établissement à vérifier", It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string[]?>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>()), Times.Once);

        // Relecture : mode et « non vérifié » exposés.
        var g = Body(await ctrl.Get()).GetProperty("data").GetProperty("institution");
        Assert.Equal("tutorat", g.GetProperty("mode").GetString());
        Assert.False(g.GetProperty("verified").GetBoolean());
    }

    [Fact]
    public async Task Un_etablissement_du_meme_nom_dans_la_meme_ville_ne_se_reclame_pas()
    {
        var (ctrl, db, _, user) = Setup();
        db.Institutions.Add(new Institution { Name = "Lycée de Bonabéri", Country = "CM", City = "Douala", Type = "lycee" });
        db.SaveChanges();
        var b = Body(await ctrl.Save(Req("lycee", "ecole", name: "  lycée de bonabéri ", city: "DOUALA")));
        Assert.False(b.GetProperty("data").GetProperty("attached").GetBoolean());
        Assert.Equal("exists", b.GetProperty("data").GetProperty("reason").GetString());
        Assert.Single(db.Institutions);
        Assert.Null(db.Users.Single(u => u.Id == user.Id).InstitutionId);
    }

    [Fact]
    public async Task Type_et_mode_incoherents_refuses()
    {
        var (ctrl, db, _, _) = Setup();
        Assert.IsType<BadRequestObjectResult>(await ctrl.Save(Req("lycee", "prepa")));
        Assert.IsType<BadRequestObjectResult>(await ctrl.Save(Req("lycee", "inconnu")));
        Assert.IsType<BadRequestObjectResult>(await ctrl.Save(Req("lycee", "ecole", city: "")));
        Assert.Empty(db.Institutions);
    }

    [Fact]
    public async Task Compte_deja_rattache_met_a_jour_son_mode()
    {
        var (ctrl, db, _, user) = Setup();
        var inst = new Institution { Name = "Prépa X", Country = "CM", City = "Yaoundé", Type = "lycee", VerifiedAt = System.DateTime.UtcNow };
        db.Institutions.Add(inst);
        db.SaveChanges();
        db.Users.Single(u => u.Id == user.Id).InstitutionId = inst.Id;
        db.SaveChanges();
        Body(await ctrl.Save(Req("centre_concours", "prepa")));
        Assert.Single(db.Institutions);
        Assert.Equal("prepa", db.Institutions.Single().Mode);
        Assert.Equal("centre_concours", db.Institutions.Single().Type);
    }

    [Fact]
    public async Task Verification_par_l_admin_et_recherche_du_reseau()
    {
        var db = TestApplicationDbContext.Create();
        var verified = new Institution { Name = "Lycée vérifié", Country = "CM", City = "Douala", Type = "lycee", VerifiedAt = System.DateTime.UtcNow };
        var pending = new Institution { Name = "Lycée nouveau", Country = "CM", City = "Douala", Type = "lycee", Mode = "ecole" };
        db.Institutions.AddRange(verified, pending);
        db.SaveChanges();
        var account = new User { Email = "nouveau@it.local", Role = "institution", IsActive = true, InstitutionId = pending.Id };
        db.Users.Add(account);
        db.SaveChanges();

        var ntfy = new Mock<INtfyService>();
        var admin = new AdminInstitutionVerificationController(db, ntfy.Object, NullLogger<AdminInstitutionVerificationController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = Principal(999, "admin"), RequestServices = new ServiceProviderStub(db) },
            },
        };
        var list = Body(await admin.Unverified()).GetProperty("data");
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal("Lycée nouveau", list[0].GetProperty("name").GetString());

        Assert.IsType<OkObjectResult>(await admin.Verify(pending.Id.ToString()));
        Assert.NotNull(db.Institutions.Single(i => i.Id == pending.Id).VerifiedAt);
        Assert.Equal(0, Body(await admin.Unverified()).GetProperty("data").GetArrayLength());
        Assert.IsType<NotFoundResult>(await admin.Verify("123456"));
    }

    private static string[] Keys(JsonElement data) => data.GetProperty("steps").EnumerateArray().Select(x => x.GetProperty("key").GetString()!).ToArray();

    [Fact]
    public async Task Guide_de_demarrage_selon_le_mode_et_sur_les_donnees_reelles()
    {
        var (ctrl, db, _, user) = Setup();
        var inst = new Institution { Name = "Groupe X", Country = "CM", City = "Douala", Type = "groupe_tutorat", Mode = "tutorat", VerifiedAt = System.DateTime.UtcNow };
        db.Institutions.Add(inst);
        db.SaveChanges();
        db.Users.Single(u => u.Id == user.Id).InstitutionId = inst.Id;
        db.SaveChanges();

        var d = Body(await ctrl.Checklist()).GetProperty("data");
        Assert.Equal("tutorat", d.GetProperty("mode").GetString());
        Assert.Equal(new[] { "profile", "groups", "students", "timetable", "homework", "license" }, Keys(d));
        Assert.Equal(0, d.GetProperty("done").GetInt32());

        // Un groupe et un code d'accès : deux étapes faites.
        db.StudyGroups.Add(new StudyGroup { OwnerId = user.Id, Name = "Mercredi", JoinCode = "AAAA2222" });
        db.InstitutionInvites.Add(new InstitutionInvite { InstitutionId = inst.Id, Code = "BBBB3333", StudentName = "Awa", CreatedByUserId = user.Id });
        db.SaveChanges();
        d = Body(await ctrl.Checklist()).GetProperty("data");
        Assert.Equal(2, d.GetProperty("done").GetInt32());

        inst.Mode = "prepa";
        db.SaveChanges();
        Assert.Equal(new[] { "profile", "groups", "students", "teachers", "mockExams", "license" }, Keys(Body(await ctrl.Checklist()).GetProperty("data")));
        inst.Mode = "ecole";
        db.SaveChanges();
        Assert.Equal(new[] { "profile", "groups", "students", "teachers", "timetable", "homework", "license" }, Keys(Body(await ctrl.Checklist()).GetProperty("data")));
    }

    [Fact]
    public async Task Guide_compte_non_rattache_ou_autre_role()
    {
        var (ctrl, _, _, _) = Setup();
        Assert.IsType<NotFoundObjectResult>(await ctrl.Checklist());
        var (eleve, _, _, _) = Setup("student");
        Assert.IsType<ForbidResult>(await eleve.Checklist());
    }

    private sealed class ServiceProviderStub : System.IServiceProvider
    {
        private readonly object _db;
        public ServiceProviderStub(object db) => _db = db;
        public object? GetService(System.Type serviceType) => serviceType.IsInstanceOfType(_db) ? _db : null;
    }
}
