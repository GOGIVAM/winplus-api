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
/// Séances, appel et compte rendu (03/12/2026, lot 2, étapes 6 et 7) : série hebdomadaire, feuille d'appel limitée
/// aux élèves acceptés du groupe, absence notée une fois pour les parents, compte rendu envoyé une seule fois et
/// visible par l'élève et son parent seulement après envoi, accès réservé à l'établissement et au professeur affecté.
/// </summary>
public class InstitutionSessionsTests
{
    private static ClaimsPrincipal Principal(int id, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim("sub", id.ToString()),
        new Claim("userId", id.ToString()), new Claim(ClaimTypes.Role, role), new Claim("role", role),
    }, "test"));

    private static JsonElement Body(IActionResult r) =>
        JsonSerializer.SerializeToElement(((ObjectResult)r).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private sealed class World
    {
        public TestApplicationDbContext Db = TestApplicationDbContext.Create();
        public User Account = null!, Teacher = null!, Outsider = null!, Lina = null!, Paul = null!, Pending = null!, Parent = null!;
        public StudyGroup Group = null!;
        public ServiceProvider Services = null!;
    }

    private static World Build()
    {
        var w = new World();
        var inst = new Institution { Name = "Groupe Excellence", Country = "CM", City = "Douala", Type = "groupe_tutorat", Mode = "tutorat", VerifiedAt = DateTime.UtcNow };
        var other = new Institution { Name = "Autre", Country = "CM", City = "Yaoundé", Type = "lycee", VerifiedAt = DateTime.UtcNow };
        w.Db.Institutions.AddRange(inst, other);
        w.Db.SaveChanges();
        w.Account = new User { Email = "etab@it.local", Role = "institution", IsActive = true, InstitutionId = inst.Id };
        w.Outsider = new User { Email = "autre@it.local", Role = "institution", IsActive = true, InstitutionId = other.Id };
        w.Teacher = new User { Email = "prof@it.local", Role = "teacher", IsActive = true };
        w.Lina = new User { Email = "lina@it.local", Role = "student", IsActive = true, FirstName = "Lina" };
        w.Paul = new User { Email = "paul@it.local", Role = "student", IsActive = true, FirstName = "Paul" };
        w.Pending = new User { Email = "attente@it.local", Role = "student", IsActive = true, FirstName = "Awa" };
        w.Parent = new User { Email = "papa@it.local", Role = "parent", IsActive = true };
        w.Db.Users.AddRange(w.Account, w.Outsider, w.Teacher, w.Lina, w.Paul, w.Pending, w.Parent);
        w.Db.SaveChanges();
        w.Group = new StudyGroup { OwnerId = w.Account.Id, Name = "Mercredi", JoinCode = "AAAA2222" };
        w.Db.StudyGroups.Add(w.Group);
        w.Db.SaveChanges();
        w.Db.StudyGroupMembers.AddRange(
            new StudyGroupMember { StudyGroupId = w.Group.Id, UserId = w.Lina.Id },
            new StudyGroupMember { StudyGroupId = w.Group.Id, UserId = w.Paul.Id },
            new StudyGroupMember { StudyGroupId = w.Group.Id, UserId = w.Pending.Id },
            new StudyGroupMember { StudyGroupId = w.Group.Id, UserId = w.Teacher.Id, Role = InstitutionTeachersController.TeacherRole });
        w.Db.InstitutionStudents.AddRange(
            new InstitutionStudent { InstitutionId = inst.Id, StudentId = w.Lina.Id, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted },
            new InstitutionStudent { InstitutionId = inst.Id, StudentId = w.Paul.Id, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted },
            new InstitutionStudent { InstitutionId = inst.Id, StudentId = w.Pending.Id, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Pending });
        w.Db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = w.Parent.Id, StudentId = w.Lina.Id, Status = "accepted", InitiatedBy = w.Parent.Id });
        w.Db.SaveChanges();
        w.Services = new ServiceCollection().AddSingleton(new Mock<INtfyService>().Object)
            // Notifications en arrière-plan : leur propre contexte, comme en production (portée dédiée).
            .AddScoped<Backend.Data.ApplicationDbContext>(_ => TestApplicationDbContext.Create()).BuildServiceProvider();
        return w;
    }

    private static InstitutionSessionsController Ctrl(World w, User u) =>
        new(w.Db, NullLogger<InstitutionSessionsController>.Instance, w.Services.GetRequiredService<IServiceScopeFactory>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(u.Id, u.Role!), RequestServices = w.Services } },
        };

    private static async Task<int> CreateOne(World w, DateTime? at = null)
    {
        var r = Body(await Ctrl(w, w.Account).Create(new(w.Group.Id, at ?? DateTime.UtcNow.AddDays(1), 90, "Fractions")));
        return r.GetProperty("data").GetProperty("ids")[0].GetInt32();
    }

    [Fact]
    public async Task Serie_hebdomadaire_et_liste()
    {
        var w = Build();
        var start = DateTime.UtcNow.AddDays(1);
        var r = Body(await Ctrl(w, w.Account).Create(new(w.Group.Id, start, 90, "Maths", RepeatWeeks: 3)));
        Assert.Equal(4, r.GetProperty("data").GetProperty("created").GetInt32());
        var starts = w.Db.ClassSessions.OrderBy(s => s.StartsAt).Select(s => s.StartsAt).ToList();
        Assert.Equal(start.AddDays(21), starts[3]);
        Assert.Equal(4, Body(await Ctrl(w, w.Account).List(w.Group.Id)).GetProperty("data").GetArrayLength());
        Assert.IsType<BadRequestObjectResult>(await Ctrl(w, w.Account).Create(new(w.Group.Id, start, 5)));
        Assert.IsType<BadRequestObjectResult>(await Ctrl(w, w.Account).Create(new(w.Group.Id, start, 60, RepeatWeeks: 99)));
    }

    [Fact]
    public async Task Acces_etablissement_et_professeur_affecte_seulement()
    {
        var w = Build();
        Assert.IsType<OkObjectResult>(await Ctrl(w, w.Teacher).Create(new(w.Group.Id, DateTime.UtcNow.AddDays(1))));
        Assert.IsType<NotFoundObjectResult>(await Ctrl(w, w.Outsider).Create(new(w.Group.Id, DateTime.UtcNow.AddDays(1))));
        Assert.IsType<NotFoundObjectResult>(await Ctrl(w, w.Lina).Create(new(w.Group.Id, DateTime.UtcNow.AddDays(1))));
        var id = await CreateOne(w);
        Assert.IsType<NotFoundObjectResult>(await Ctrl(w, w.Outsider).Get(id.ToString()));
    }

    [Fact]
    public async Task Feuille_d_appel_eleves_acceptes_et_absence_notee_une_fois()
    {
        var w = Build();
        var id = await CreateOne(w);
        var sheet = Body(await Ctrl(w, w.Account).Get(id.ToString())).GetProperty("data").GetProperty("students");
        Assert.Equal(new[] { "Lina", "Paul" }, sheet.EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToArray());

        var first = Body(await Ctrl(w, w.Teacher).Attendance(id.ToString(), new(new List<InstitutionSessionsController.AttendanceItem>
        {
            new(w.Lina.Id, "absent", null), new(w.Paul.Id, "present", "Très bonne participation"),
        }))).GetProperty("data");
        Assert.Equal(1, first.GetProperty("parentsNotified").GetInt32());
        // Rappel de l'appel : Lina toujours absente, parents déjà prévenus.
        var again = Body(await Ctrl(w, w.Teacher).Attendance(id.ToString(), new(new List<InstitutionSessionsController.AttendanceItem>
        {
            new(w.Lina.Id, "absent", null),
        }))).GetProperty("data");
        Assert.Equal(0, again.GetProperty("parentsNotified").GetInt32());
        Assert.Equal(2, w.Db.ClassAttendance.Count());

        Assert.IsType<BadRequestObjectResult>(await Ctrl(w, w.Account).Attendance(id.ToString(), new(new List<InstitutionSessionsController.AttendanceItem> { new(w.Pending.Id, "present", null) })));
        Assert.IsType<BadRequestObjectResult>(await Ctrl(w, w.Account).Attendance(id.ToString(), new(new List<InstitutionSessionsController.AttendanceItem> { new(w.Lina.Id, "malade", null) })));
    }

    [Fact]
    public async Task Compte_rendu_envoye_une_fois_et_visible_apres_envoi()
    {
        var w = Build();
        var id = await CreateOne(w, DateTime.UtcNow.AddHours(-2));
        await Ctrl(w, w.Account).Attendance(id.ToString(), new(new List<InstitutionSessionsController.AttendanceItem> { new(w.Lina.Id, "late", "Arrivée 15 min en retard") }));

        Assert.IsType<BadRequestObjectResult>(await Ctrl(w, w.Account).Report(id.ToString(), new(null, null, Send: true)));
        Assert.IsType<OkObjectResult>(await Ctrl(w, w.Account).Report(id.ToString(), new("Fractions : addition et simplification.", "Exercices 4 à 7")));

        // Pas encore envoyé : le parent voit la séance, pas le compte rendu.
        var before = Body(await Ctrl(w, w.Parent).Mine(w.Lina.Id.ToString())).GetProperty("data")[0];
        Assert.Equal(JsonValueKind.Null, before.GetProperty("report").ValueKind);
        Assert.Equal("late", before.GetProperty("status").GetString());

        Assert.IsType<OkObjectResult>(await Ctrl(w, w.Account).Report(id.ToString(), new(null, null, Send: true)));
        Assert.IsType<ConflictObjectResult>(await Ctrl(w, w.Account).Report(id.ToString(), new(null, null, Send: true)));
        var after = Body(await Ctrl(w, w.Parent).Mine(w.Lina.Id.ToString())).GetProperty("data")[0];
        Assert.Equal("Fractions : addition et simplification.", after.GetProperty("report").GetString());
        Assert.Equal("Exercices 4 à 7", after.GetProperty("homeworkText").GetString());
        Assert.Equal("Arrivée 15 min en retard", after.GetProperty("note").GetString());

        // L'élève lit ses séances ; un parent non relié est refusé.
        Assert.Equal(1, Body(await Ctrl(w, w.Lina).Mine()).GetProperty("data").GetArrayLength());
        var stranger = new User { Email = "x@it.local", Role = "parent", IsActive = true };
        w.Db.Users.Add(stranger);
        w.Db.SaveChanges();
        Assert.IsType<NotFoundObjectResult>(await Ctrl(w, stranger).Mine(w.Lina.Id.ToString()));
    }

    [Fact]
    public async Task Deplacer_et_retirer_une_seance()
    {
        var w = Build();
        var id = await CreateOne(w);
        var later = DateTime.UtcNow.AddDays(3);
        Assert.IsType<OkObjectResult>(await Ctrl(w, w.Account).Update(id.ToString(), new(later, 120, "Géométrie")));
        var s = w.Db.ClassSessions.Single();
        Assert.Equal((later, 120, "Géométrie"), (s.StartsAt, s.DurationMinutes, s.Topic));
        Assert.IsType<OkObjectResult>(await Ctrl(w, w.Account).Delete(id.ToString()));
        Assert.Equal(0, Body(await Ctrl(w, w.Account).List(w.Group.Id)).GetProperty("data").GetArrayLength());
    }
}
