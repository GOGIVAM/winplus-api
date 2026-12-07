using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Prépa, lot 3 étape 11 : progression vers l'objectif (concours blancs publiés), résultats réels saisis par
/// l'établissement, taux de réussite calculé par le serveur et publié seulement au choix de l'établissement
/// et à partir de 5 présents.
/// </summary>
public class PrepaRealResultTests
{
    // ── Calcul du taux ────────────────────────────────────────────────────────────────────────────────────

    private static PrepaRealResult R(string outcome, int year = 2027, string exam = "BAC_C") =>
        new() { ExamType = exam, ExamLabel = exam, Year = year, Outcome = outcome };

    [Fact]
    public void Taux_admis_sur_presents_absents_exclus_publiable_a_partir_de_5()
    {
        var lignes = PrepaSuccessRate.Compute(new[]
        {
            R("admis"), R("admis"), R("admis"), R("echoue"), R("absent"),          // 3 / 4 présents : 75 %, non publiable
            R("admis", 2026), R("admis", 2026), R("echoue", 2026), R("echoue", 2026), R("echoue", 2026), R("admis", 2026),
        });
        Assert.Equal(2, lignes.Count);
        var l27 = lignes[0];
        Assert.Equal(2027, l27.Year);
        Assert.Equal((3, 1, 1, 4, 75), (l27.Admitted, l27.Failed, l27.Absent, l27.Presented, l27.Rate!.Value));
        Assert.False(l27.Publishable);
        var l26 = lignes[1];
        Assert.Equal((3, 6, 50), (l26.Admitted, l26.Presented, l26.Rate!.Value));
        Assert.True(l26.Publishable);
        Assert.Null(PrepaSuccessRate.Rate(0, 0));
        Assert.Equal(67, PrepaSuccessRate.Rate(2, 3));
    }

    [Fact]
    public void Page_publique_d_un_concours_codes_rattaches()
    {
        Assert.Contains("BAC_D", PrepaSuccessRate.CodesForSlug("bac"));
        Assert.Equal(new[] { "ENSP" }, PrepaSuccessRate.CodesForSlug("Polytechnique"));
        Assert.Empty(PrepaSuccessRate.CodesForSlug("essec"));
    }

    // ── Contrôleurs ───────────────────────────────────────────────────────────────────────────────────────

    private static ClaimsPrincipal Principal(int id, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim("sub", id.ToString()),
        new Claim("userId", id.ToString()), new Claim(ClaimTypes.Role, role), new Claim("role", role),
    }, "test"));

    private static JsonElement Body(IActionResult r) =>
        JsonSerializer.SerializeToElement(((ObjectResult)r).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static int Status(IActionResult r) => r is ObjectResult o ? o.StatusCode ?? 200 : r is StatusCodeResult s ? s.StatusCode : 200;

    private sealed class World
    {
        public TestApplicationDbContext Db = TestApplicationDbContext.Create();
        public Institution Inst = null!;
        public User Account = null!, Other = null!, Parent = null!;
        public List<User> Candidates = new();
        public StudyGroup Session = null!, NoExam = null!;
        public ServiceProvider Services = null!;
    }

    private static World Build(int candidats = 6)
    {
        var w = new World();
        w.Inst = new Institution { Name = "Prépa Excellence", Country = "CM", City = "Yaoundé", Type = "centre_concours", VerifiedAt = DateTime.UtcNow };
        var autre = new Institution { Name = "Autre prépa", Country = "CM", City = "Douala", Type = "centre_concours", VerifiedAt = DateTime.UtcNow };
        w.Db.Institutions.AddRange(w.Inst, autre);
        w.Db.SaveChanges();
        w.Account = new User { Email = "prepa@it.local", Role = "institution", IsActive = true, InstitutionId = w.Inst.Id };
        w.Other = new User { Email = "autre@it.local", Role = "institution", IsActive = true, InstitutionId = autre.Id };
        w.Parent = new User { Email = "maman@it.local", Role = "parent", IsActive = true };
        w.Db.Users.AddRange(w.Account, w.Other, w.Parent);
        for (var i = 0; i < candidats; i++)
            w.Candidates.Add(new User { Email = $"c{i}@it.local", Role = "student", IsActive = true, FirstName = $"C{i}", LastName = "Test" });
        w.Db.Users.AddRange(w.Candidates);
        w.Db.SaveChanges();
        w.Session = new StudyGroup
        {
            OwnerId = w.Account.Id, Name = "Prépa Bac C 2027", JoinCode = "BACC2027",
            ExamType = "BAC_C", ExamDate = new DateTime(2027, 6, 10, 0, 0, 0, DateTimeKind.Utc),
        };
        w.NoExam = new StudyGroup { OwnerId = w.Account.Id, Name = "Soutien", JoinCode = "SOUTIEN1" };
        w.Db.StudyGroups.AddRange(w.Session, w.NoExam);
        w.Db.SaveChanges();
        foreach (var c in w.Candidates)
            w.Db.StudyGroupMembers.Add(new StudyGroupMember { StudyGroupId = w.Session.Id, UserId = c.Id });
        w.Db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = w.Parent.Id, StudentId = w.Candidates[0].Id, Status = "accepted", InitiatedBy = w.Parent.Id });
        w.Db.SaveChanges();
        w.Services = new ServiceCollection().AddSingleton(new Mock<INtfyService>().Object).AddSingleton<Backend.Data.ApplicationDbContext>(w.Db).BuildServiceProvider();
        return w;
    }

    private static ControllerContext Context(World w, User? u) => new()
    {
        HttpContext = new DefaultHttpContext { User = u == null ? new ClaimsPrincipal(new ClaimsIdentity()) : Principal(u.Id, u.Role!), RequestServices = w.Services },
    };

    private static PrepaResultsController Ctl(World w, User u) => new(w.Db) { ControllerContext = Context(w, u) };
    private static PrepaPublicResultsController Public(World w) => new(w.Db) { ControllerContext = Context(w, null) };
    private static PrepaMockContestsController Contests(World w) =>
        new(w.Db, NullLogger<PrepaMockContestsController>.Instance, w.Services.GetRequiredService<IServiceScopeFactory>()) { ControllerContext = Context(w, w.Account) };

    private static PrepaResultsController.ResultsRequest Resultats(World w, params string?[] issues) =>
        new(issues.Select((o, i) => new PrepaResultsController.ResultEntry(w.Candidates[i].Id, o, o == "admis" && i == 0 ? "Mention Bien" : null)).ToList());

    [Fact]
    public async Task Saisie_refus_controle_et_effacement()
    {
        var w = Build();
        var c = Ctl(w, w.Account);
        var sid = w.Session.Id.ToString();
        Assert.Equal(400, Status(await c.SetResults(w.NoExam.Id.ToString(), Resultats(w, "admis"))));
        Assert.Equal(400, Status(await c.SetResults(sid, new(new() { new(w.Candidates[0].Id, "reçu") }))));
        Assert.Equal(400, Status(await c.SetResults(sid, new(new() { new(w.Candidates[0].Id, "admis", new string('x', 61)) }))));
        Assert.Equal(404, Status(await c.SetResults(sid, new(new() { new(w.Other.Id, "admis") }))));
        Assert.Equal(404, Status(await Ctl(w, w.Other).SetResults(sid, Resultats(w, "admis"))));
        Assert.IsType<ForbidResult>(await Ctl(w, w.Candidates[0]).SetResults(sid, Resultats(w, "admis")));
        Assert.Empty(w.Db.PrepaRealResults);

        Assert.Equal(200, Status(await c.SetResults(sid, Resultats(w, "admis", "ECHOUE", "absent"))));
        var r0 = w.Db.PrepaRealResults.Single(r => r.StudentId == w.Candidates[0].Id);
        Assert.Equal(("admis", "Mention Bien", 2027, "BAC_C", "Baccalauréat C"), (r0.Outcome, r0.Mention, r0.Year, r0.ExamType, r0.ExamLabel));
        Assert.Equal("echoue", w.Db.PrepaRealResults.Single(r => r.StudentId == w.Candidates[1].Id).Outcome);

        // Vide : effacé.
        Assert.Equal(200, Status(await c.SetResults(sid, new(new() { new(w.Candidates[2].Id, "") }))));
        Assert.Equal(2, w.Db.PrepaRealResults.Count());
    }

    [Fact]
    public async Task Taux_publie_au_choix_de_l_etablissement_et_a_partir_de_5_presents()
    {
        var w = Build();
        var c = Ctl(w, w.Account);
        var sid = w.Session.Id.ToString();
        // 4 présents (3 admis) + 1 absent : pas encore publiable.
        await c.SetResults(sid, Resultats(w, "admis", "admis", "admis", "echoue", "absent"));
        var vue = Body(await c.Overview()).GetProperty("data");
        Assert.False(vue.GetProperty("publishSuccessRate").GetBoolean());
        var taux = vue.GetProperty("rates")[0];
        Assert.Equal(75, taux.GetProperty("rate").GetInt32());
        Assert.False(taux.GetProperty("publishable").GetBoolean());
        Assert.Equal(6, vue.GetProperty("sessions")[0].GetProperty("candidates").GetArrayLength());
        Assert.Equal(1, vue.GetProperty("sessions").GetArrayLength()); // la session sans examen n'apparaît pas

        // Non publié : rien en public.
        Assert.Empty(Body(await Public(w).Get(concours: "bac")).GetProperty("data").EnumerateArray());

        Assert.Equal(200, Status(await c.SetSettings(new(true))));
        // Publié mais 4 présents : toujours rien.
        Assert.Empty(Body(await Public(w).Get(concours: "bac")).GetProperty("data").EnumerateArray());

        // 5e présent : 4 admis sur 5 = 80 %, visible sur la page du Bac, pas sur celle du BEPC.
        await c.SetResults(sid, new(new() { new(w.Candidates[5].Id, "admis") }));
        var pub = Body(await Public(w).Get(concours: "bac")).GetProperty("data");
        var ligne = Assert.Single(pub.EnumerateArray());
        Assert.Equal(80, ligne.GetProperty("rate").GetInt32());
        Assert.Equal(5, ligne.GetProperty("presented").GetInt32());
        Assert.Equal(4, ligne.GetProperty("admitted").GetInt32());
        Assert.Equal(2027, ligne.GetProperty("year").GetInt32());
        Assert.Equal("Prépa Excellence", ligne.GetProperty("institutionName").GetString());
        Assert.Equal(w.Inst.PublicId, ligne.GetProperty("institutionId").GetGuid());
        Assert.Empty(Body(await Public(w).Get(concours: "bepc")).GetProperty("data").EnumerateArray());
        Assert.Single(Body(await Public(w).Get(institution: w.Inst.PublicId.ToString())).GetProperty("data").EnumerateArray());
        Assert.Equal(400, Status(await Public(w).Get()));

        // Établissement non vérifié : retiré du public.
        w.Inst.VerifiedAt = null;
        w.Db.SaveChanges();
        Assert.Empty(Body(await Public(w).Get(concours: "bac")).GetProperty("data").EnumerateArray());
        w.Inst.VerifiedAt = DateTime.UtcNow;
        w.Db.SaveChanges();

        // L'établissement retire la publication.
        await c.SetSettings(new(false));
        Assert.Empty(Body(await Public(w).Get(concours: "bac")).GetProperty("data").EnumerateArray());
    }

    [Fact]
    public async Task Progression_du_candidat_et_du_parent_vers_l_objectif()
    {
        var w = Build(candidats: 2);
        var a = w.Candidates[0];
        var b = w.Candidates[1];
        var contests = Contests(w);

        async Task Concours(string titre, decimal noteA, decimal noteB)
        {
            var r = await contests.Create(new(titre, new() { w.Session.Id }, new() { new("Mathématiques", 1) }, 1));
            var id = Body(r).GetProperty("data").GetProperty("id").GetInt32();
            var paper = w.Db.PrepaMockContestPapers.Single(p => p.ContestId == id).Id;
            await contests.SetMarks(id.ToString(), paper, new(new() { new(a.Id, noteA), new(b.Id, noteB) }));
            // Publication posée directement : Publish prévient en tâche de fond sur le même contexte de test.
            var c = w.Db.PrepaMockContests.Single(x => x.Id == id);
            c.ResultsPublishedAt = DateTime.UtcNow.AddMinutes(w.Db.PrepaMockContests.Count());
            w.Db.SaveChanges();
        }

        // Avant toute publication : la session et son compte à rebours, sans point.
        var vide = Body(await Ctl(w, a).Progress()).GetProperty("data")[0];
        Assert.Equal("BAC_C", vide.GetProperty("exam").GetProperty("type").GetString());
        Assert.Equal(0, vide.GetProperty("progress").GetProperty("points").GetArrayLength());

        await Concours("Concours blanc n°1", 9, 13);
        // Un concours non publié ne compte pas.
        await contests.Create(new("Brouillon", new() { w.Session.Id }, new() { new("Mathématiques", 1) }, 1));
        await Concours("Concours blanc n°2", 12, 11);

        var p = Body(await Ctl(w, a).Progress()).GetProperty("data")[0].GetProperty("progress");
        Assert.Equal(2, p.GetProperty("points").GetArrayLength());
        Assert.Equal("Concours blanc n°1", p.GetProperty("points")[0].GetProperty("title").GetString());
        Assert.Equal(12m, p.GetProperty("last").GetDecimal());
        Assert.Equal(3m, p.GetProperty("trend").GetDecimal());
        // Objectif : barre du dernier concours (une place, prise par A à 12).
        Assert.Equal(12m, p.GetProperty("target").GetDecimal());
        Assert.Equal(0m, p.GetProperty("gap").GetDecimal());

        var pb = Body(await Ctl(w, w.Parent).Progress(a.Id.ToString())).GetProperty("data")[0].GetProperty("progress");
        Assert.Equal(12m, pb.GetProperty("last").GetDecimal());
        Assert.Equal(404, Status(await Ctl(w, w.Parent).Progress(b.Id.ToString())));

        // Vue de l'établissement : même progression ; résultat réel visible ensuite chez le candidat.
        var vue = Body(await Ctl(w, w.Account).Overview()).GetProperty("data").GetProperty("sessions")[0].GetProperty("candidates");
        var cb = vue.EnumerateArray().First(x => x.GetProperty("studentId").GetInt32() == b.Id).GetProperty("progress");
        Assert.Equal(-2m, cb.GetProperty("trend").GetDecimal());
        await Ctl(w, w.Account).SetResults(w.Session.Id.ToString(), new(new() { new(a.Id, "admis", "Mention Assez bien") }));
        var res = Body(await Ctl(w, a).Progress()).GetProperty("data")[0].GetProperty("result");
        Assert.Equal("admis", res.GetProperty("outcome").GetString());
        Assert.Equal("Mention Assez bien", res.GetProperty("mention").GetString());
    }
}
