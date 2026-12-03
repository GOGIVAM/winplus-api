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
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Invitations nominatives d'élèves (03/12/2026, étape 1.2) : l'import crée un code pour chaque élève sans compte ;
/// l'élève le saisit (rattaché, accepté, placé dans sa classe créée au besoin), le parent aussi (relié à l'enfant,
/// dans les deux ordres) ; un code ne sert qu'à un élève et un parent ; codes faux limités ; un élève qui accepte
/// un rattachement importé est placé dans sa classe.
/// </summary>
public class InstitutionInvitesTests
{
    private static ClaimsPrincipal Principal(int id, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim("sub", id.ToString()),
        new Claim("userId", id.ToString()), new Claim(ClaimTypes.Role, role), new Claim("role", role),
    }, "test"));

    private sealed class World
    {
        public TestApplicationDbContext Db = TestApplicationDbContext.Create();
        public Institution Inst = null!;
        public User Account = null!, Student = null!, Parent = null!, Other = null!;
        public IMemoryCache Cache = new MemoryCache(new MemoryCacheOptions());
    }

    private static World Build()
    {
        var w = new World();
        w.Inst = new Institution { Name = "Groupe Excellence", Country = "CM", City = "Douala", Type = "groupe_tutorat", Mode = "tutorat" };
        w.Db.Institutions.Add(w.Inst);
        w.Db.SaveChanges();
        w.Account = new User { Email = "etab@it.local", Role = "institution", IsActive = true, InstitutionId = w.Inst.Id };
        w.Student = new User { Email = "lina@it.local", Role = "student", IsActive = true };
        w.Parent = new User { Email = "papa@it.local", Role = "parent", IsActive = true };
        w.Other = new User { Email = "autre@it.local", Role = "student", IsActive = true };
        w.Db.Users.AddRange(w.Account, w.Student, w.Parent, w.Other);
        w.Db.SaveChanges();
        return w;
    }

    private static InstitutionInvitesController Ctrl(World w, User u) => new(w.Db, w.Cache, NullLogger<InstitutionInvitesController>.Instance)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(u.Id, u.Role!) } },
    };

    private static JsonElement Body(IActionResult r) =>
        JsonSerializer.SerializeToElement(((ObjectResult)r).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static InstitutionInvite Invite(World w, string code = "ABCD2345", string group = "Groupe du mercredi")
    {
        var i = new InstitutionInvite
        {
            InstitutionId = w.Inst.Id, Code = code, StudentName = "Lina Mballa", GroupName = group, Level = "3e",
            ParentName = "Papa Mballa", ParentPhone = "699000000", CreatedByUserId = w.Account.Id,
        };
        w.Db.InstitutionInvites.Add(i);
        w.Db.SaveChanges();
        return i;
    }

    [Fact]
    public async Task L_eleve_saisit_son_code_rattache_accepte_et_place_dans_son_groupe_cree_au_besoin()
    {
        var w = Build();
        Invite(w);
        var r = Body(await Ctrl(w, w.Student).Claim(new("abcd-2345")));
        Assert.Equal("student", r.GetProperty("data").GetProperty("joinedAs").GetString());
        Assert.Equal("Groupe Excellence", r.GetProperty("data").GetProperty("institutionName").GetString());

        var link = Assert.Single(w.Db.InstitutionStudents);
        Assert.Equal(w.Student.Id, link.StudentId);
        Assert.Equal(InstitutionAttachmentStatuses.Accepted, link.ConfirmationStatus);
        Assert.Equal("Groupe du mercredi", link.GroupName);
        var group = Assert.Single(w.Db.StudyGroups);
        Assert.Equal("Groupe du mercredi", group.Name);
        Assert.Equal(w.Account.Id, group.OwnerId);
        Assert.Equal("3e", group.Subject);
        Assert.Contains(w.Db.StudyGroupMembers, m => m.StudyGroupId == group.Id && m.UserId == w.Student.Id);

        // Ressaisir son propre code ne duplique rien ; un autre élève est refusé.
        Assert.IsType<OkObjectResult>(await Ctrl(w, w.Student).Claim(new("ABCD2345")));
        Assert.Single(w.Db.StudyGroupMembers);
        Assert.IsType<ConflictObjectResult>(await Ctrl(w, w.Other).Claim(new("ABCD2345")));
    }

    [Fact]
    public async Task Groupe_existant_reutilise_sans_distinction_de_casse()
    {
        var w = Build();
        w.Db.StudyGroups.Add(new StudyGroup { OwnerId = w.Account.Id, Name = "GROUPE DU MERCREDI", JoinCode = "ZZZZ2222" });
        w.Db.SaveChanges();
        Invite(w);
        await Ctrl(w, w.Student).Claim(new("ABCD2345"));
        Assert.Single(w.Db.StudyGroups);
        Assert.Single(w.Db.StudyGroupMembers);
    }

    [Fact]
    public async Task Parent_relie_a_l_enfant_dans_les_deux_ordres()
    {
        // Parent d'abord, élève ensuite.
        var w = Build();
        Invite(w);
        var p = Body(await Ctrl(w, w.Parent).Claim(new("ABCD2345")));
        Assert.Equal("parent", p.GetProperty("data").GetProperty("joinedAs").GetString());
        Assert.Empty(w.Db.ParentStudentLinks);
        await Ctrl(w, w.Student).Claim(new("ABCD2345"));
        var link = Assert.Single(w.Db.ParentStudentLinks);
        Assert.Equal((w.Parent.Id, w.Student.Id, "accepted"), (link.ParentId, link.StudentId, link.Status));

        // Élève d'abord, parent ensuite.
        var w2 = Build();
        Invite(w2, "WXYZ7890");
        await Ctrl(w2, w2.Student).Claim(new("WXYZ7890"));
        await Ctrl(w2, w2.Parent).Claim(new("WXYZ7890"));
        Assert.Single(w2.Db.ParentStudentLinks.Where(l => l.Status == "accepted"));
    }

    [Fact]
    public async Task Codes_faux_limites_et_roles_refuses()
    {
        var w = Build();
        Invite(w);
        for (var i = 0; i < InstitutionInvitesController.MaxFailedClaimsPerHour; i++)
            Assert.IsType<NotFoundObjectResult>(await Ctrl(w, w.Student).Claim(new("FAUX" + i.ToString("0000"))));
        var blocked = await Ctrl(w, w.Student).Claim(new("ABCD2345"));
        Assert.Equal(429, ((ObjectResult)blocked).StatusCode);
        Assert.Empty(w.Db.InstitutionStudents);

        var r = await Ctrl(w, w.Account).Claim(new("ABCD2345"));
        Assert.Equal(403, ((ObjectResult)r).StatusCode);
    }

    [Fact]
    public async Task L_etablissement_liste_et_retire_ses_codes()
    {
        var w = Build();
        var a = Invite(w);
        var b = Invite(w, "QRST4567", "Groupe du samedi");
        await Ctrl(w, w.Student).Claim(new("ABCD2345"));

        var list = Body(await Ctrl(w, w.Account).List());
        Assert.Equal(2, list.GetProperty("total").GetInt32());
        Assert.Equal(1, list.GetProperty("joined").GetInt32());
        Assert.Equal(1, Body(await Ctrl(w, w.Account).List("groupe du samedi")).GetProperty("total").GetInt32());

        Assert.IsType<ConflictObjectResult>(await Ctrl(w, w.Account).Revoke(a.Id.ToString()));
        Assert.IsType<OkObjectResult>(await Ctrl(w, w.Account).Revoke(b.Id.ToString()));
        Assert.Equal(1, Body(await Ctrl(w, w.Account).List()).GetProperty("total").GetInt32());
        Assert.IsType<NotFoundObjectResult>(await Ctrl(w, w.Student).Claim(new("QRST4567")));
        Assert.IsType<ForbidResult>(await Ctrl(w, w.Student).List());
    }

    [Fact]
    public async Task Code_normalise_et_tire_sur_l_alphabet_des_groupes()
    {
        Assert.Equal("ABCD2345", InstitutionEnrollment.NormalizeCode(" abcd-2345 "));
        var w = Build();
        var code = await InstitutionEnrollment.NewInviteCodeAsync(w.Db);
        Assert.Equal(8, code.Length);
        Assert.All(code, c => Assert.Contains(c, Backend.Utils.JoinCodes.Alphabet));
    }

    [Fact]
    public async Task Import_invite_les_eleves_sans_compte_et_place_l_eleve_qui_accepte()
    {
        var w = Build();
        var services = new ServiceCollection().AddSingleton(new Mock<INtfyService>().Object).BuildServiceProvider();
        var import = new InstitutionStudentsController(w.Db, NullLogger<InstitutionStudentsController>.Instance,
            services.GetRequiredService<IServiceScopeFactory>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(w.Account.Id, "institution"), RequestServices = services } },
        };
        var res = Body(await import.Import(w.Inst.Id.ToString(), new ImportStudentsRequest
        {
            Rows = new List<ImportStudentRow>
            {
                new() { Email = "lina@it.local", Group = "Tle D", Level = "Terminale" },
                new() { Name = "Awa Ndi", Group = "Tle D", Level = "Terminale", ParentName = "Mme Ndi", ParentPhone = "677112233" },
                new() { Name = "Awa Ndi", Group = "Tle D", Matricule = "M-42" }, // même élève : même invitation
                new() { Email = "inconnu@it.local", Name = "Paul Eto", Group = "1re C" },
                new() { Email = "inconnu2@it.local" },
                new() { },
            },
        })).GetProperty("data");
        Assert.Equal(1, res.GetProperty("imported").GetInt32());
        Assert.Equal(2, res.GetProperty("invited").GetInt32());
        Assert.Equal(2, res.GetProperty("rejected").GetInt32());

        var awa = w.Db.InstitutionInvites.Single(i => i.StudentName == "Awa Ndi");
        Assert.Equal(("Tle D", "Terminale", "M-42", "Mme Ndi", "677112233"), (awa.GroupName, awa.Level, awa.Matricule, awa.ParentName, awa.ParentPhone));
        Assert.Equal(2, w.Db.InstitutionInvites.Count());
        Assert.Empty(w.Db.StudyGroupMembers); // aucun élève placé avant son consentement

        // Réimporter le même fichier ne crée pas de nouveaux codes.
        await import.Import(w.Inst.Id.ToString(), new ImportStudentsRequest { Rows = new List<ImportStudentRow> { new() { Name = "Awa Ndi", Group = "Tle D" } } });
        Assert.Equal(2, w.Db.InstitutionInvites.Count());

        // L'élève importé par son e-mail accepte : il est placé dans « Tle D ».
        var link = w.Db.InstitutionStudents.Single(s => s.StudentId == w.Student.Id);
        var student = new StudentController(NullLogger<StudentController>.Instance, w.Db, new Mock<IDailyScoreService>().Object, new Mock<IAssignmentService>().Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(w.Student.Id, "student") } },
        };
        Assert.IsType<OkObjectResult>(await student.AcceptInstitutionAttachment(link.Id));
        var group = Assert.Single(w.Db.StudyGroups);
        Assert.Equal("Tle D", group.Name);
        Assert.Contains(w.Db.StudyGroupMembers, m => m.StudyGroupId == group.Id && m.UserId == w.Student.Id);

        // Awa saisit son code ensuite : même groupe.
        var awaUser = new User { Email = "awa@it.local", Role = "student", IsActive = true };
        w.Db.Users.Add(awaUser);
        w.Db.SaveChanges();
        await Ctrl(w, awaUser).Claim(new(awa.Code));
        Assert.Single(w.Db.StudyGroups);
        Assert.Equal(2, w.Db.StudyGroupMembers.Count(m => m.StudyGroupId == group.Id));
    }
}
