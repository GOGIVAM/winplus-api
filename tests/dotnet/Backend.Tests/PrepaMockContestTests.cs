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
using S = Backend.Services.PrepaContestScoring;

namespace Backend.Tests;

/// <summary>
/// Prépa, lot 3 étape 10 : concours blancs à plusieurs épreuves (coefficients, note sur 20, classement,
/// admissibilité simulée, saisie des notes de copies papier, épreuve en ligne par un examen blanc).
/// </summary>
public class PrepaMockContestTests
{
    // ── Calcul ────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly S.Paper Maths = new(1, "Mathématiques", 4, 20), Physique = new(2, "Physique", 2, 40);

    private static S.Result Calcul(Dictionary<(int, int), S.Entered> notes, S.Rules? regles = null,
        Dictionary<(int, int), double>? enLigne = null, params int[] candidats) =>
        S.Compute(new[] { Maths, Physique }, candidats, notes, enLigne ?? new(), regles ?? new S.Rules(null, null, null));

    private static S.Entered N(decimal m) => new(m, false);

    [Fact]
    public void Moyenne_ponderee_sur_20_bareme_ramene_sur_20()
    {
        // Maths 14/20 (coef 4), physique 20/40 = 10/20 (coef 2) : (56 + 20) / 6 = 12,67.
        var r = Calcul(new() { [(1, 10)] = N(14), [(2, 10)] = N(20) }, candidats: 10);
        var row = Assert.Single(r.Rows);
        Assert.Equal(12.67m, row.Average);
        Assert.Equal(10m, row.Papers[1].Mark);
        Assert.Equal(1, row.Rank);
        Assert.Equal("ranked", row.Status);
        Assert.True(row.Admissible);
    }

    [Fact]
    public void Note_saisie_prime_sur_la_copie_en_ligne_et_copie_en_ligne_sur_20()
    {
        var enLigne = new Dictionary<(int, int), double> { [(1, 10)] = 75, [(1, 11)] = 50 };
        var r = Calcul(new() { [(1, 10)] = N(9), [(2, 10)] = N(20), [(2, 11)] = N(20) }, enLigne: enLigne, candidats: new[] { 10, 11 });
        var a = r.Rows.Single(x => x.StudentId == 10);
        var b = r.Rows.Single(x => x.StudentId == 11);
        Assert.Equal(9m, a.Papers[0].Mark);
        Assert.Equal("entered", a.Papers[0].Source);
        Assert.Equal(10m, b.Papers[0].Mark); // 50 % = 10/20
        Assert.Equal("online", b.Papers[0].Source);
    }

    [Fact]
    public void Absent_elimine_copie_attendue_non_classe()
    {
        var r = Calcul(new()
        {
            [(1, 10)] = N(12), [(2, 10)] = N(24),
            [(1, 11)] = N(18), [(2, 11)] = new S.Entered(null, true),
            [(1, 12)] = N(15),
        }, candidats: new[] { 10, 11, 12 });
        Assert.Equal(10, r.Rows[0].StudentId);
        Assert.Equal(1, r.Rows[0].Rank);
        var absent = r.Rows.Single(x => x.StudentId == 11);
        Assert.Equal("absent", absent.Status);
        Assert.True(absent.Eliminated);
        Assert.Null(absent.Rank);
        Assert.False(absent.Admissible);
        var attendu = r.Rows.Single(x => x.StudentId == 12);
        Assert.Equal("pending", attendu.Status);
        Assert.Null(attendu.Average);
        Assert.Equal(15m, attendu.PartialAverage);
    }

    [Fact]
    public void Ex_aequo_au_meme_rang()
    {
        var r = Calcul(new()
        {
            [(1, 10)] = N(12), [(2, 10)] = N(24),
            [(1, 11)] = N(12), [(2, 11)] = N(24),
            [(1, 12)] = N(8), [(2, 12)] = N(16),
        }, candidats: new[] { 10, 11, 12 });
        Assert.Equal(new int?[] { 1, 1, 3 }, r.Rows.Select(x => x.Rank).ToArray());
    }

    [Fact]
    public void Places_seuil_et_note_eliminatoire()
    {
        // 10 : 16 ; 11 : 15 mais 4 en physique (sous 5 = éliminé) ; 12 : 13 ; 13 : 9 (sous le seuil de 10).
        var notes = new Dictionary<(int, int), S.Entered>
        {
            [(1, 10)] = N(16), [(2, 10)] = N(32),
            [(1, 11)] = N(20), [(2, 11)] = N(8),
            [(1, 12)] = N(13), [(2, 12)] = N(26),
            [(1, 13)] = N(9), [(2, 13)] = N(18),
        };
        var r = Calcul(notes, new S.Rules(AdmitCount: 2, PassMark: 10, EliminatoryMark: 5), candidats: new[] { 10, 11, 12, 13 });
        var admis = r.Rows.Where(x => x.Admissible).Select(x => x.StudentId).ToArray();
        // L'éliminé, classé 2e, ne prend pas de place : les deux places vont à 10 et 12.
        Assert.Equal(new[] { 10, 12 }, admis);
        Assert.True(r.Rows.Single(x => x.StudentId == 11).Eliminated);
        Assert.Equal(2, r.Rows.Single(x => x.StudentId == 11).Rank);
        Assert.Equal(2, r.Admissible);
        Assert.Equal(13m, r.AdmissionBar);
    }

    [Fact]
    public void Ex_aequo_du_dernier_admis_admis_aussi()
    {
        var r = Calcul(new()
        {
            [(1, 10)] = N(16), [(2, 10)] = N(32),
            [(1, 11)] = N(12), [(2, 11)] = N(24),
            [(1, 12)] = N(12), [(2, 12)] = N(24),
        }, new S.Rules(2, null, null), candidats: new[] { 10, 11, 12 });
        Assert.Equal(3, r.Admissible);
    }

    // ── Contrôleur ────────────────────────────────────────────────────────────────────────────────────────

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
        public User Account = null!, Other = null!, Awa = null!, Paul = null!, Parent = null!;
        public StudyGroup Session = null!;
        public InstitutionMockExam Online = null!;
        public ServiceProvider Services = null!;
        /// <summary>Services des tâches de fond (notifications) : un autre contexte, pour ne pas croiser les requêtes du test.</summary>
        public ServiceProvider Background = null!;
    }

    private static World Build()
    {
        var w = new World();
        var inst = new Institution { Name = "Prépa Excellence", Country = "CM", City = "Yaoundé", Type = "centre_concours", VerifiedAt = DateTime.UtcNow };
        var autre = new Institution { Name = "Autre prépa", Country = "CM", City = "Douala", Type = "centre_concours", VerifiedAt = DateTime.UtcNow };
        w.Db.Institutions.AddRange(inst, autre);
        w.Db.SaveChanges();
        w.Account = new User { Email = "prepa@it.local", Role = "institution", IsActive = true, InstitutionId = inst.Id };
        w.Other = new User { Email = "autre@it.local", Role = "institution", IsActive = true, InstitutionId = autre.Id };
        w.Awa = new User { Email = "awa@it.local", Role = "student", IsActive = true, FirstName = "Awa", LastName = "Ndi" };
        w.Paul = new User { Email = "paul@it.local", Role = "student", IsActive = true, FirstName = "Paul", LastName = "Eto" };
        w.Parent = new User { Email = "maman@it.local", Role = "parent", IsActive = true };
        w.Db.Users.AddRange(w.Account, w.Other, w.Awa, w.Paul, w.Parent);
        w.Db.SaveChanges();
        w.Session = new StudyGroup { OwnerId = w.Account.Id, Name = "Prépa ENSP 2027", JoinCode = "ENSP2027" };
        w.Db.StudyGroups.Add(w.Session);
        w.Db.SaveChanges();
        w.Db.StudyGroupMembers.AddRange(
            new StudyGroupMember { StudyGroupId = w.Session.Id, UserId = w.Awa.Id },
            new StudyGroupMember { StudyGroupId = w.Session.Id, UserId = w.Paul.Id });
        w.Db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = w.Parent.Id, StudentId = w.Awa.Id, Status = "accepted", InitiatedBy = w.Parent.Id });
        var quiz = new Quiz { Title = "Physique ENSP", Subject = "Physique" };
        w.Db.Quizzes.Add(quiz);
        w.Db.SaveChanges();
        var ouverture = DateTime.UtcNow.AddDays(-3);
        w.Online = new InstitutionMockExam
        {
            InstitutionId = inst.Id, CreatedByUserId = w.Account.Id, QuizId = quiz.Id, Title = "Physique en ligne",
            GroupIds = w.Session.Id.ToString(), OpensAt = ouverture, ClosesAt = DateTime.UtcNow.AddDays(-1), DurationMinutes = 60,
        };
        w.Db.InstitutionMockExams.Add(w.Online);
        // Copies en ligne : Awa 80 % (16/20), Paul 40 % (8/20).
        w.Db.QuizAttempts.AddRange(
            new QuizAttempt { QuizId = quiz.Id, UserId = w.Awa.Id, Score = 80, IsCompleted = true, StartedAt = ouverture.AddHours(1), CompletedAt = ouverture.AddHours(1).AddMinutes(50) },
            new QuizAttempt { QuizId = quiz.Id, UserId = w.Paul.Id, Score = 40, IsCompleted = true, StartedAt = ouverture.AddHours(2), CompletedAt = ouverture.AddHours(2).AddMinutes(40) });
        w.Db.SaveChanges();
        w.Services = new ServiceCollection().AddSingleton(new Mock<INtfyService>().Object).AddSingleton<Backend.Data.ApplicationDbContext>(w.Db).BuildServiceProvider();
        w.Background = new ServiceCollection().AddSingleton(new Mock<INtfyService>().Object)
            .AddSingleton<Backend.Data.ApplicationDbContext>(TestApplicationDbContext.Create()).BuildServiceProvider();
        return w;
    }

    private static PrepaMockContestsController Ctl(World w, User u) =>
        new(w.Db, NullLogger<PrepaMockContestsController>.Instance, w.Background.GetRequiredService<IServiceScopeFactory>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(u.Id, u.Role!), RequestServices = w.Services } },
        };

    private static async Task<int> Creer(World w, int? places = null)
    {
        var r = await Ctl(w, w.Account).Create(new PrepaMockContestsController.CreateContestRequest("Concours blanc ENSP n°1",
            new() { w.Session.Id },
            new()
            {
                new("Mathématiques", 4),                                // copie papier sur 20
                new("Physique", 2, null, w.Online.Id),                  // en ligne
                new("Français", 1, 40),                                 // copie papier sur 40
            }, places, 10, 5));
        Assert.Equal(200, Status(r));
        return Body(r).GetProperty("data").GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task Creation_refus_titre_session_epreuves_coefficient_examen_d_un_autre()
    {
        var w = Build();
        var c = Ctl(w, w.Account);
        Assert.Equal(400, Status(await c.Create(new(" ", new() { w.Session.Id }, new() { new("Maths", 1) }))));
        Assert.Equal(400, Status(await c.Create(new("CB", new(), new() { new("Maths", 1) }))));
        Assert.Equal(400, Status(await c.Create(new("CB", new() { w.Session.Id }, new()))));
        Assert.Equal(400, Status(await c.Create(new("CB", new() { w.Session.Id }, new() { new("Maths", 0) }))));
        Assert.Equal(400, Status(await c.Create(new("CB", new() { w.Session.Id }, new() { new("", 1) }))));
        Assert.Equal(400, Status(await c.Create(new("CB", new() { w.Session.Id }, new() { new("Maths", 1) }, null, 25))));
        // Session ou examen blanc d'un autre établissement.
        Assert.Equal(404, Status(await Ctl(w, w.Other).Create(new("CB", new() { w.Session.Id }, new() { new("Maths", 1) }))));
        Assert.Equal(404, Status(await c.Create(new("CB", new() { w.Session.Id }, new() { new("Maths", 1, null, 9999) }))));
        Assert.Empty(w.Db.PrepaMockContests);
    }

    [Fact]
    public async Task Saisie_des_copies_papier_epreuve_en_ligne_classement_et_admissibilite()
    {
        var w = Build();
        var id = await Creer(w, places: 1);
        var papers = w.Db.PrepaMockContestPapers.OrderBy(p => p.SortOrder).ToList();
        var c = Ctl(w, w.Account);

        // Avant saisie : les copies papier sont attendues, personne n'est classé.
        var avant = Body(await c.Get(id.ToString())).GetProperty("data");
        Assert.Equal(0, avant.GetProperty("ranked").GetInt32());
        Assert.Equal(2, avant.GetProperty("candidates").GetInt32());

        // Hors barème refusé ; candidat inconnu refusé.
        Assert.Equal(400, Status(await c.SetMarks(id.ToString(), papers[0].Id, new(new() { new(w.Awa.Id, 21) }))));
        Assert.Equal(404, Status(await c.SetMarks(id.ToString(), papers[0].Id, new(new() { new(w.Other.Id, 10) }))));

        Assert.Equal(200, Status(await c.SetMarks(id.ToString(), papers[0].Id, new(new() { new(w.Awa.Id, 14), new(w.Paul.Id, 15) }))));
        Assert.Equal(200, Status(await c.SetMarks(id.ToString(), papers[2].Id, new(new() { new(w.Awa.Id, 30), new(w.Paul.Id, 24) }))));

        var d = Body(await c.Get(id.ToString())).GetProperty("data");
        var rows = d.GetProperty("rows");
        // Awa : (14×4 + 16×2 + 15×1) / 7 = 14,71 ; Paul : (15×4 + 8×2 + 12×1) / 7 = 12,57.
        Assert.Equal(w.Awa.Id, rows[0].GetProperty("studentId").GetInt32());
        Assert.Equal(14.71m, rows[0].GetProperty("average").GetDecimal());
        Assert.Equal("online", rows[0].GetProperty("marks")[1].GetProperty("source").GetString());
        Assert.Equal(12.57m, rows[1].GetProperty("average").GetDecimal());
        Assert.True(rows[0].GetProperty("admissible").GetBoolean());
        Assert.False(rows[1].GetProperty("admissible").GetBoolean()); // une seule place
        Assert.Equal(1, d.GetProperty("admissible").GetInt32());
        Assert.Equal(14.71m, d.GetProperty("admissionBar").GetDecimal());

        // Note saisie sur l'épreuve en ligne : elle prime ; effacée, la copie en ligne revient.
        await c.SetMarks(id.ToString(), papers[1].Id, new(new() { new(w.Paul.Id, 20) }));
        Assert.Equal("entered", Body(await c.Get(id.ToString())).GetProperty("data").GetProperty("rows")
            .EnumerateArray().First(r => r.GetProperty("studentId").GetInt32() == w.Paul.Id).GetProperty("marks")[1].GetProperty("source").GetString());
        await c.SetMarks(id.ToString(), papers[1].Id, new(new() { new(w.Paul.Id, null) }));
        Assert.Equal(2, w.Db.PrepaMockContestMarks.Count(m => m.PaperId == papers[0].Id));
        Assert.Empty(w.Db.PrepaMockContestMarks.Where(m => m.PaperId == papers[1].Id));

        // Absent à une épreuve : éliminé.
        await c.SetMarks(id.ToString(), papers[2].Id, new(new() { new(w.Paul.Id, null, true) }));
        var paul = Body(await c.Get(id.ToString())).GetProperty("data").GetProperty("rows")
            .EnumerateArray().First(r => r.GetProperty("studentId").GetInt32() == w.Paul.Id);
        Assert.Equal("absent", paul.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Resultats_visibles_du_candidat_et_du_parent_apres_publication_seulement()
    {
        var w = Build();
        var id = await Creer(w);
        var papers = w.Db.PrepaMockContestPapers.OrderBy(p => p.SortOrder).ToList();
        var c = Ctl(w, w.Account);
        await c.SetMarks(id.ToString(), papers[0].Id, new(new() { new(w.Awa.Id, 14), new(w.Paul.Id, 15) }));
        await c.SetMarks(id.ToString(), papers[2].Id, new(new() { new(w.Awa.Id, 30), new(w.Paul.Id, 24) }));

        var avant = Body(await Ctl(w, w.Awa).Mine()).GetProperty("data");
        Assert.Equal(1, avant.GetArrayLength());
        Assert.False(avant[0].GetProperty("published").GetBoolean());
        Assert.Equal(JsonValueKind.Null, avant[0].GetProperty("result").ValueKind);
        Assert.Equal(3, avant[0].GetProperty("papers").GetArrayLength());

        Assert.Equal(200, Status(await c.Publish(id.ToString())));
        Assert.Equal(409, Status(await c.Publish(id.ToString())));

        var apres = Body(await Ctl(w, w.Awa).Mine()).GetProperty("data")[0].GetProperty("result");
        Assert.Equal(1, apres.GetProperty("rank").GetInt32());
        Assert.Equal(14.71m, apres.GetProperty("average").GetDecimal());
        Assert.True(apres.GetProperty("admissible").GetBoolean());
        Assert.Equal(2, apres.GetProperty("ranked").GetInt32());

        var parent = Body(await Ctl(w, w.Parent).Mine(w.Awa.Id.ToString())).GetProperty("data")[0].GetProperty("result");
        Assert.Equal(1, parent.GetProperty("rank").GetInt32());
        Assert.Equal(404, Status(await Ctl(w, w.Parent).Mine(w.Paul.Id.ToString())));
    }

    [Fact]
    public async Task Seul_l_etablissement_proprietaire_lit_saisit_publie_et_supprime()
    {
        var w = Build();
        var id = await Creer(w);
        var paper = w.Db.PrepaMockContestPapers.First().Id;
        var autre = Ctl(w, w.Other);
        Assert.Equal(404, Status(await autre.Get(id.ToString())));
        Assert.Equal(404, Status(await autre.SetMarks(id.ToString(), paper, new(new() { new(w.Awa.Id, 10) }))));
        Assert.Equal(404, Status(await autre.Publish(id.ToString())));
        Assert.Equal(404, Status(await autre.Delete(id.ToString())));
        Assert.IsType<ForbidResult>(await Ctl(w, w.Awa).Get(id.ToString()));
        Assert.Empty(Body(await autre.List()).GetProperty("data").EnumerateArray());

        Assert.Equal(1, Body(await Ctl(w, w.Account).List()).GetProperty("data").GetArrayLength());
        Assert.Equal(200, Status(await Ctl(w, w.Account).Delete(id.ToString())));
        Assert.Empty(Body(await Ctl(w, w.Account).List()).GetProperty("data").EnumerateArray());
    }
}
