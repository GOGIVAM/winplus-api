using System;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 30/11 : l'espace professeur (api/teacher/*) était ouvert à tout compte connecté.
    /// Ses contrôleurs sont réservés aux professeurs (répétiteurs compris) et à l'administration, comme les classes.
    /// L'élève passe par d'autres routes (/courses, /my-courses, /api/student/assignments/{id}/submit).
    /// </summary>
    public class TeacherControllerAccessTests
    {
        public static TheoryData<Type> EspaceProfesseur => new()
        {
            typeof(TeacherController),
            typeof(TeacherContentController),
            typeof(TeacherCourseController),
            typeof(AssignmentsController),
            typeof(TeacherClassesController),
        };

        [Theory]
        [MemberData(nameof(EspaceProfesseur))]
        public void Controleur_EstReserveAuxProfesseursEtAdmins(Type controleur)
        {
            var attr = controleur.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(attr);
            Assert.Equal("teacher,admin", attr!.Roles);
        }

        [Theory]
        [MemberData(nameof(EspaceProfesseur))]
        public void Controleur_AucuneActionNeRouvreLAcces(Type controleur)
        {
            var actions = controleur.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            Assert.DoesNotContain(actions, m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null);
            // Un [Authorize] d'action se cumule avec celui de la classe et n'élargit rien,
            // mais on garde la règle simple : aucune action ne redéfinit l'accès.
            Assert.DoesNotContain(actions, m => m.GetCustomAttribute<AuthorizeAttribute>() != null);
        }

        [Theory]
        [InlineData("student", false)]
        [InlineData("parent", false)]
        [InlineData("institution", false)]
        [InlineData("teacher", true)]
        [InlineData("admin", true)]
        public async Task RegleDeRole_LaissePasserSeulementProfesseursEtAdmins(string role, bool attendu)
        {
            var roles = typeof(TeacherController).GetCustomAttribute<AuthorizeAttribute>()!.Roles!.Split(',');
            var requirement = new RolesAuthorizationRequirement(roles);
            var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }, "Test"));
            var context = new AuthorizationHandlerContext(new[] { requirement }, user, null);

            await requirement.HandleAsync(context);

            Assert.Equal(attendu, context.HasSucceeded);
        }
    }
}
