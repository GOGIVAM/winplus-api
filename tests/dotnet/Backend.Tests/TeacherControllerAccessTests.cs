using System.Linq;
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
    /// Il est réservé aux professeurs (répétiteurs compris) et à l'administration, comme les classes.
    /// </summary>
    public class TeacherControllerAccessTests
    {
        [Fact]
        public void TeacherController_EstReserveAuxProfesseursEtAdmins_CommeLesClasses()
        {
            var attr = typeof(TeacherController).GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(attr);
            Assert.Equal("teacher,admin", attr!.Roles);
            Assert.Equal(attr.Roles, typeof(TeacherClassesController).GetCustomAttribute<AuthorizeAttribute>()!.Roles);
        }

        [Fact]
        public void TeacherController_AucuneActionNeRouvreLAcces()
        {
            var actions = typeof(TeacherController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            Assert.DoesNotContain(actions, m => m.GetCustomAttribute<AllowAnonymousAttribute>() != null);
            // Une action portant son propre [Authorize] sans rôle n'élargit rien (les attributs se cumulent),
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
