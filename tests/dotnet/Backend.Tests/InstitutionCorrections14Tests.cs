using System;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Corrections visibles du mode établissement (03/12/2026, étape 1.4) : modifier un devoir et une annonce, région
/// choisie parmi les dix régions, vrais élèves actifs et places occupées dans les chiffres clés.
/// </summary>
public class InstitutionCorrections14Tests
{
    private static ClaimsPrincipal Principal(int id, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim("sub", id.ToString()),
        new Claim("userId", id.ToString()), new Claim(ClaimTypes.Role, role), new Claim("role", role),
    }, "test"));

    private static JsonElement Body(IActionResult r) =>
        JsonSerializer.SerializeToElement(((ObjectResult)r).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static (TestApplicationDbContext Db, Institution Inst, User Account, StudyGroup Group) World()
    {
        var db = TestApplicationDbContext.Create();
        var inst = new Institution { Name = "Lycée X", Country = "CM", City = "Douala", Type = "lycee", VerifiedAt = DateTime.UtcNow };
        db.Institutions.Add(inst);
        db.SaveChanges();
        var account = new User { Email = "etab@it.local", Role = "institution", IsActive = true, InstitutionId = inst.Id };
        db.Users.Add(account);
        db.SaveChanges();
        var group = new StudyGroup { OwnerId = account.Id, Name = "Tle D", JoinCode = "AAAA2222" };
        db.StudyGroups.Add(group);
        db.SaveChanges();
        return (db, inst, account, group);
    }

    private static ControllerContext Ctx(int id, string role, IServiceProvider? services = null) =>
        new() { HttpContext = new DefaultHttpContext { User = Principal(id, role), RequestServices = services! } };

    [Fact]
    public async Task Devoir_modifie_sans_perdre_le_devoir()
    {
        var (db, inst, account, group) = World();
        var quiz = new Quiz { Title = "Fractions", Subject = "Mathématiques" };
        db.Quizzes.Add(quiz);
        db.SaveChanges();
        var h = new InstitutionHomework { InstitutionId = inst.Id, StudyGroupId = group.Id, CreatedByUserId = account.Id, QuizId = quiz.Id, Title = "Fractions" };
        db.InstitutionHomework.Add(h);
        db.SaveChanges();
        var services = new ServiceCollection().BuildServiceProvider();
        var ctrl = new InstitutionHomeworkController(db, new Mock<IQuizService>().Object, NullLogger<InstitutionHomeworkController>.Instance,
            services.GetRequiredService<IServiceScopeFactory>()) { ControllerContext = Ctx(account.Id, "institution", services) };

        var due = DateTime.UtcNow.AddDays(3);
        Assert.IsType<OkObjectResult>(await ctrl.Update(h.Id.ToString(), new("Fractions, exercices 1 à 5", "Rendre avant vendredi", due)));
        var saved = db.InstitutionHomework.Single();
        Assert.Equal(("Fractions, exercices 1 à 5", "Rendre avant vendredi"), (saved.Title, saved.Instructions));
        Assert.Equal(due, saved.DueDate);

        Assert.IsType<OkObjectResult>(await ctrl.Update(h.Id.ToString(), new(null, null, null, ClearDueDate: true)));
        Assert.Null(db.InstitutionHomework.Single().DueDate);
        Assert.IsType<BadRequestObjectResult>(await ctrl.Update(h.Id.ToString(), new("  ", null, null)));
        Assert.IsType<BadRequestObjectResult>(await ctrl.Update(h.Id.ToString(), new(null, null, DateTime.UtcNow.AddDays(-1))));

        var other = new InstitutionHomeworkController(db, new Mock<IQuizService>().Object, NullLogger<InstitutionHomeworkController>.Instance,
            services.GetRequiredService<IServiceScopeFactory>()) { ControllerContext = Ctx(999, "student", services) };
        Assert.IsType<ForbidResult>(await other.Update(h.Id.ToString(), new("x", null, null)));
    }

    [Fact]
    public async Task Annonce_corrigee_sans_nouvelle_notification()
    {
        var (db, inst, account, _) = World();
        var a = new InstitutionAnnouncement { InstitutionId = inst.Id, AuthorUserId = account.Id, Title = "Réunion", Content = "Lundi", RecipientCount = 12 };
        db.InstitutionAnnouncements.Add(a);
        db.SaveChanges();
        var services = new ServiceCollection().BuildServiceProvider();
        var ctrl = new InstitutionAnnouncementsController(db, NullLogger<InstitutionAnnouncementsController>.Instance,
            services.GetRequiredService<IServiceScopeFactory>()) { ControllerContext = Ctx(account.Id, "institution", services) };

        Assert.IsType<OkObjectResult>(await ctrl.Update(a.Id.ToString(), new("Réunion des parents", "Lundi à 15 h", "urgent", null)));
        var saved = db.InstitutionAnnouncements.Single();
        Assert.Equal(("Réunion des parents", "Lundi à 15 h", "urgent", 12), (saved.Title, saved.Content, saved.Type, saved.RecipientCount));
        Assert.NotNull(saved.UpdatedAt);
        Assert.IsType<BadRequestObjectResult>(await ctrl.Update(a.Id.ToString(), new(null, " ", null, null)));
    }

    [Theory]
    [InlineData("littoral", "Littoral")]
    [InlineData("Extreme nord", "Extrême-Nord")]
    [InlineData("  sud-ouest ", "Sud-Ouest")]
    [InlineData("Paris", null)]
    public void Region_canonique(string saisie, string? attendu) => Assert.Equal(attendu, InstitutionModes.CanonicalRegion(saisie));

    [Fact]
    public async Task Fiche_region_dans_la_liste()
    {
        var (db, inst, account, _) = World();
        var ctrl = new InstitutionProfileController(db, new Mock<INtfyService>().Object, NullLogger<InstitutionProfileController>.Instance)
        { ControllerContext = Ctx(account.Id, "institution") };
        Assert.IsType<OkObjectResult>(await ctrl.Update(new InstitutionProfileController.UpdateInstitutionProfileRequest { Region = "littoral" }));
        Assert.Equal("Littoral", db.Institutions.Single().Region);
        var refused = await ctrl.Update(new InstitutionProfileController.UpdateInstitutionProfileRequest { Region = "Paris" });
        Assert.Equal(400, ((ObjectResult)refused).StatusCode);
        Assert.Equal("Littoral", db.Institutions.Single().Region);
    }

    [Fact]
    public async Task Chiffres_cles_eleves_actifs_sur_30_jours()
    {
        var (db, inst, account, _) = World();
        var actif = new User { Email = "a@it.local", Role = "student", IsActive = true, LastLoginAt = DateTime.UtcNow.AddDays(-2) };
        var dormant = new User { Email = "d@it.local", Role = "student", IsActive = true, LastLoginAt = DateTime.UtcNow.AddDays(-60) };
        var refuse = new User { Email = "r@it.local", Role = "student", IsActive = true, LastLoginAt = DateTime.UtcNow };
        db.Users.AddRange(actif, dormant, refuse);
        db.SaveChanges();
        db.InstitutionStudents.AddRange(
            new InstitutionStudent { InstitutionId = inst.Id, StudentId = actif.Id, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted },
            new InstitutionStudent { InstitutionId = inst.Id, StudentId = dormant.Id, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted },
            new InstitutionStudent { InstitutionId = inst.Id, StudentId = refuse.Id, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Refused });
        db.SaveChanges();
        var services = new ServiceCollection().AddSingleton(new Mock<INtfyService>().Object).BuildServiceProvider();
        var ctrl = new InstitutionStudentsController(db, NullLogger<InstitutionStudentsController>.Instance, services.GetRequiredService<IServiceScopeFactory>())
        { ControllerContext = Ctx(account.Id, "institution", services) };
        var d = Body(await ctrl.GetKpis(inst.Id.ToString())).GetProperty("data");
        Assert.Equal(2, d.GetProperty("studentsTotal").GetInt32());
        Assert.Equal(1, d.GetProperty("activeStudents").GetInt32());
        Assert.Equal(50, d.GetProperty("engagementRate").GetInt32());
        Assert.Equal(0, d.GetProperty("licensesUsed").GetInt32()); // aucune licence : aucune place occupée
    }
}
