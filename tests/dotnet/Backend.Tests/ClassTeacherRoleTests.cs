using System;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Lot 4 étape 15b : rôles des enseignants dans une classe du mode École. Professeur de matière : ses matières seulement ;
/// professeur principal : toute la classe en lecture, résultats, bulletins et absences ; publication : établissement seul ;
/// un enseignant révoqué ou retiré de la classe perd tout accès.
/// </summary>
public class ClassTeacherRoleTests
{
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
        public User Account = null!, Maths = null!, Head = null!, Outsider = null!, Awa = null!;
        public StudyGroup Class = null!;
        public GradingPeriod Seq1 = null!;
    }

    private static World Build()
    {
        var w = new World();
        w.Inst = new Institution { Name = "Collège Test", Country = "CM", City = "Douala", Type = "ecole" };
        w.Db.Institutions.Add(w.Inst);
        w.Db.SaveChanges();
        w.Account = new User { Email = "ecole@it.local", Role = "institution", IsActive = true, InstitutionId = w.Inst.Id };
        w.Maths = new User { Email = "maths@it.local", Role = "teacher", IsActive = true, FirstName = "Prof", LastName = "Maths" };
        w.Head = new User { Email = "principal@it.local", Role = "teacher", IsActive = true, FirstName = "Prof", LastName = "Principal" };
        w.Outsider = new User { Email = "dehors@it.local", Role = "teacher", IsActive = true, FirstName = "Prof", LastName = "Dehors" };
        w.Awa = new User { Email = "awa@it.local", Role = "student", IsActive = true, FirstName = "Awa", LastName = "Ngono" };
        w.Db.Users.AddRange(w.Account, w.Maths, w.Head, w.Outsider, w.Awa);
        w.Db.SaveChanges();
        w.Class = new StudyGroup { OwnerId = w.Account.Id, Name = "6e A", JoinCode = "SIXA" };
        w.Db.StudyGroups.Add(w.Class);
        w.Db.SaveChanges();
        w.Db.StudyGroupMembers.AddRange(
            new StudyGroupMember { StudyGroupId = w.Class.Id, UserId = w.Awa.Id },
            new StudyGroupMember { StudyGroupId = w.Class.Id, UserId = w.Maths.Id, Role = InstitutionTeachersController.TeacherRole },
            new StudyGroupMember { StudyGroupId = w.Class.Id, UserId = w.Head.Id, Role = InstitutionTeachersController.TeacherRole });
        foreach (var t in new[] { w.Maths, w.Head, w.Outsider })
            w.Db.InstitutionTeacherLinks.Add(new InstitutionTeacherLink { InstitutionId = w.Inst.Id, TeacherId = t.Id, Status = "accepted", InitiatedBy = w.Account.Id });
        w.Db.InstitutionStudents.Add(new InstitutionStudent { InstitutionId = w.Inst.Id, StudentId = w.Awa.Id, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted });
        w.Db.SubjectCoefficients.AddRange(
            new SubjectCoefficient { InstitutionId = w.Inst.Id, StudyGroupId = w.Class.Id, Subject = "Mathématiques", Coefficient = 4 },
            new SubjectCoefficient { InstitutionId = w.Inst.Id, StudyGroupId = w.Class.Id, Subject = "Français", Coefficient = 3 });
        w.Db.SchoolYears.Add(new SchoolYear { InstitutionId = w.Inst.Id, Label = "2026-2027", Status = SchoolYearStatuses.Active });
        w.Seq1 = new GradingPeriod { InstitutionId = w.Inst.Id, SchoolYear = "2026-2027", Kind = GradingPeriodKinds.Sequence, Name = "Séquence 1", Ordinal = 1 };
        w.Db.GradingPeriods.Add(w.Seq1);
        w.Db.SaveChanges();
        return w;
    }

    private static T Ctl<T>(T c, User u) where T : ControllerBase
    {
        c.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(u.Id, u.Role!) } };
        return c;
    }

    private static InstitutionClassRolesController Roles(World w, User u) => Ctl(new InstitutionClassRolesController(w.Db), u);
    private static InstitutionGradesController Grades(World w, User u) => Ctl(new InstitutionGradesController(w.Db), u);
    private static InstitutionReportCardsController Reports(World w, User u) => Ctl(new InstitutionReportCardsController(w.Db), u);
    private static InstitutionAbsencesController Absences(World w, User u) => Ctl(new InstitutionAbsencesController(w.Db), u);

    private static async Task<World> WithRoles()
    {
        var w = Build();
        var r = await Roles(w, w.Account).Put(w.Class.Id, new(w.Head.Id, new()
        {
            new("Mathématiques", w.Maths.Id), new("Français", w.Head.Id),
        }));
        Assert.Equal(200, Status(r));
        return w;
    }

    [Fact]
    public async Task Etablissement_definit_principal_et_professeurs_de_matiere()
    {
        var w = await WithRoles();
        var data = Body(await Roles(w, w.Account).Get(w.Class.Id)).GetProperty("data");
        Assert.Equal(w.Head.Id, data.GetProperty("head").GetProperty("teacherId").GetInt32());
        var subjects = data.GetProperty("subjects").EnumerateArray().ToDictionary(x => x.GetProperty("subject").GetString()!, x => x.GetProperty("teacherId").GetInt32());
        Assert.Equal(w.Maths.Id, subjects["Mathématiques"]);
        Assert.Equal(w.Head.Id, subjects["Français"]);
        Assert.Equal(2, data.GetProperty("teachers").GetArrayLength()); // l'enseignant non affecté n'est pas proposé
    }

    [Fact]
    public async Task Refus_enseignant_non_affecte_matiere_hors_classe_et_compte_enseignant()
    {
        var w = Build();
        Assert.Equal(400, Status(await Roles(w, w.Account).Put(w.Class.Id, new(w.Outsider.Id, null))));
        Assert.Equal(400, Status(await Roles(w, w.Account).Put(w.Class.Id, new(null, new() { new("Physique", w.Maths.Id) }))));
        Assert.Equal(404, Status(await Roles(w, w.Maths).Put(w.Class.Id, new(w.Maths.Id, null))));
        Assert.Equal(404, Status(await Roles(w, w.Maths).Get(w.Class.Id)));
    }

    [Fact]
    public async Task Professeur_de_matiere_voit_et_saisit_seulement_sa_matiere()
    {
        var w = await WithRoles();
        var grid = Body(await Grades(w, w.Maths).Grid(w.Class.Id, w.Seq1.Id)).GetProperty("data");
        var subjects = grid.GetProperty("subjects").EnumerateArray().Select(x => x.GetProperty("subject").GetString()).ToList();
        Assert.Equal(new[] { "Mathématiques" }, subjects);

        var ok = await Grades(w, w.Maths).SaveGrades(w.Class.Id, w.Seq1.Id, new(new() { new(w.Awa.Id, "Mathématiques", 14m) }));
        Assert.Equal(200, Status(ok));
        var refus = await Grades(w, w.Maths).SaveGrades(w.Class.Id, w.Seq1.Id, new(new() { new(w.Awa.Id, "Français", 12m) }));
        Assert.Equal(403, Status(refus));
        Assert.Single(w.Db.SequenceGrades.Where(g => g.StudentId == w.Awa.Id));

        // Pas de résultats ni de registre des absences pour un simple professeur de matière ; pas de coefficients à modifier.
        Assert.Equal(404, Status(await Reports(w, w.Maths).Results(w.Class.Id, w.Seq1.Id)));
        Assert.Equal(404, Status(await Absences(w, w.Maths).Register(w.Class.Id)));
        Assert.Equal(404, Status(await Grades(w, w.Maths).SetCoefficients(w.Class.Id, new(new() { new("Mathématiques", 9m) }))));
    }

    [Fact]
    public async Task Principal_lit_toute_la_classe_saisit_ses_matieres_mais_ne_publie_pas()
    {
        var w = await WithRoles();
        await Grades(w, w.Maths).SaveGrades(w.Class.Id, w.Seq1.Id, new(new() { new(w.Awa.Id, "Mathématiques", 14m) }));

        var grid = Body(await Grades(w, w.Head).Grid(w.Class.Id, w.Seq1.Id)).GetProperty("data");
        var editable = grid.GetProperty("subjects").EnumerateArray()
            .ToDictionary(x => x.GetProperty("subject").GetString()!, x => x.GetProperty("editable").GetBoolean());
        Assert.False(editable["Mathématiques"]);
        Assert.True(editable["Français"]);
        Assert.Equal(403, Status(await Grades(w, w.Head).SaveGrades(w.Class.Id, w.Seq1.Id, new(new() { new(w.Awa.Id, "Mathématiques", 2m) }))));
        Assert.Equal(200, Status(await Grades(w, w.Head).SaveGrades(w.Class.Id, w.Seq1.Id, new(new() { new(w.Awa.Id, "Français", 10m) }))));

        var results = Body(await Reports(w, w.Head).Results(w.Class.Id, w.Seq1.Id)).GetProperty("data");
        Assert.Equal(12.29m, results.GetProperty("students")[0].GetProperty("average").GetDecimal()); // (14*4 + 10*3) / 7
        Assert.Equal(200, Status(await Absences(w, w.Head).Register(w.Class.Id)));
        Assert.Equal(404, Status(await Reports(w, w.Head).Publish(new(w.Class.Id, w.Seq1.Id, null))));
        Assert.Equal(200, Status(await Reports(w, w.Account).Publish(new(w.Class.Id, w.Seq1.Id, null))));
    }

    [Fact]
    public async Task Revocation_ou_retrait_de_la_classe_coupe_l_acces()
    {
        var w = await WithRoles();
        w.Db.InstitutionTeacherLinks.Remove(w.Db.InstitutionTeacherLinks.Single(l => l.TeacherId == w.Maths.Id));
        w.Db.SaveChanges();
        Assert.Equal(404, Status(await Grades(w, w.Maths).Grid(w.Class.Id, w.Seq1.Id)));

        var teachers = Ctl(new InstitutionTeachersController(w.Db, NullLogger<InstitutionTeachersController>.Instance), w.Account);
        Assert.Equal(200, Status(await teachers.RemoveFromGroup(w.Class.Id.ToString(), w.Head.Id.ToString())));
        Assert.Empty(w.Db.ClassTeacherRoles.Where(r => r.TeacherId == w.Head.Id));
        Assert.Equal(404, Status(await Reports(w, w.Head).Results(w.Class.Id, w.Seq1.Id)));
    }

    [Fact]
    public async Task Mes_classes_de_l_enseignant()
    {
        var w = await WithRoles();
        var mine = Body(await Roles(w, w.Head).Mine()).GetProperty("data");
        var row = Assert.Single(mine.EnumerateArray());
        Assert.True(row.GetProperty("isHead").GetBoolean());
        Assert.Equal("Collège Test", row.GetProperty("institutionName").GetString());
        Assert.Equal(new[] { "Français" }, row.GetProperty("subjects").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Empty(Body(await Roles(w, w.Outsider).Mine()).GetProperty("data").EnumerateArray());
    }
}
