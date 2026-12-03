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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Information des parents (03/12/2026, étape 1.5) : un parent relié lit les devoirs et les examens blancs de son
/// enfant (?childId=) ; un parent non relié, ou sans enfant désigné, est refusé ; l'élève lit toujours les siens.
/// </summary>
public class InstitutionParentInfoTests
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
        public User Account = null!, Child = null!, Parent = null!, Stranger = null!;
        public ServiceProvider Services = null!;
    }

    private static World Build()
    {
        var w = new World();
        var inst = new Institution { Name = "Lycée X", Country = "CM", City = "Douala", Type = "lycee", VerifiedAt = DateTime.UtcNow };
        w.Db.Institutions.Add(inst);
        w.Db.SaveChanges();
        w.Account = new User { Email = "etab@it.local", Role = "institution", IsActive = true, InstitutionId = inst.Id };
        w.Child = new User { Email = "lina@it.local", Role = "student", IsActive = true, FirstName = "Lina" };
        w.Parent = new User { Email = "papa@it.local", Role = "parent", IsActive = true };
        w.Stranger = new User { Email = "autre@it.local", Role = "parent", IsActive = true };
        w.Db.Users.AddRange(w.Account, w.Child, w.Parent, w.Stranger);
        w.Db.SaveChanges();
        var group = new StudyGroup { OwnerId = w.Account.Id, Name = "Tle D", JoinCode = "AAAA2222" };
        w.Db.StudyGroups.Add(group);
        w.Db.SaveChanges();
        w.Db.StudyGroupMembers.Add(new StudyGroupMember { StudyGroupId = group.Id, UserId = w.Child.Id });
        w.Db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = w.Parent.Id, StudentId = w.Child.Id, Status = "accepted", InitiatedBy = w.Parent.Id });
        var quiz = new Quiz { Title = "Fractions", Subject = "Mathématiques" };
        w.Db.Quizzes.Add(quiz);
        w.Db.SaveChanges();
        w.Db.InstitutionHomework.Add(new InstitutionHomework
        {
            InstitutionId = inst.Id, StudyGroupId = group.Id, CreatedByUserId = w.Account.Id, QuizId = quiz.Id, Title = "Fractions",
            DueDate = DateTime.UtcNow.AddDays(2),
        });
        w.Db.SaveChanges();
        w.Services = new ServiceCollection().AddSingleton(new Mock<INtfyService>().Object).AddSingleton<Backend.Data.ApplicationDbContext>(w.Db).BuildServiceProvider();
        return w;
    }

    private static InstitutionHomeworkController Homework(World w, User u) =>
        new(w.Db, new Mock<IQuizService>().Object, NullLogger<InstitutionHomeworkController>.Instance, w.Services.GetRequiredService<IServiceScopeFactory>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(u.Id, u.Role!), RequestServices = w.Services } },
        };

    [Fact]
    public async Task Le_parent_relie_lit_les_devoirs_de_son_enfant()
    {
        var w = Build();
        var data = Body(await Homework(w, w.Parent).Mine(w.Child.Id.ToString())).GetProperty("data");
        Assert.Equal(1, data.GetArrayLength());
        Assert.Equal("Fractions", data[0].GetProperty("title").GetString());
        Assert.Equal("pending", data[0].GetProperty("status").GetString());

        // L'élève lit toujours les siens, sans paramètre.
        Assert.Equal(1, Body(await Homework(w, w.Child).Mine()).GetProperty("data").GetArrayLength());
    }

    [Fact]
    public async Task Parent_non_relie_ou_sans_enfant_designe_refuse()
    {
        var w = Build();
        Assert.IsType<NotFoundObjectResult>(await Homework(w, w.Stranger).Mine(w.Child.Id.ToString()));
        Assert.IsType<NotFoundObjectResult>(await Homework(w, w.Parent).Mine());
    }

    [Fact]
    public async Task Examens_blancs_de_l_enfant_pour_le_parent()
    {
        var w = Build();
        var ctrl = new InstitutionMockExamsController(w.Db, new Mock<IQuizService>().Object, NullLogger<InstitutionMockExamsController>.Instance,
            w.Services.GetRequiredService<IServiceScopeFactory>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(w.Parent.Id, "parent"), RequestServices = w.Services } },
        };
        Assert.IsType<OkObjectResult>(await ctrl.Mine(w.Child.Id.ToString()));
        var stranger = new InstitutionMockExamsController(w.Db, new Mock<IQuizService>().Object, NullLogger<InstitutionMockExamsController>.Instance,
            w.Services.GetRequiredService<IServiceScopeFactory>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(w.Stranger.Id, "parent"), RequestServices = w.Services } },
        };
        Assert.IsType<NotFoundObjectResult>(await stranger.Mine(w.Child.Id.ToString()));
    }
}
