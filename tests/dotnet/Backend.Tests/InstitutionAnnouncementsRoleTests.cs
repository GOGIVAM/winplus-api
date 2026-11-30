using System.Reflection;
using Backend.Controllers;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit du 30/11 : POST /institution/announcements par un élève renvoyait 400 (validation du corps) au lieu de 403.
    /// Le rôle est désormais exigé par l'attribut, évalué avant la validation ; le fil des élèves reste ouvert.
    /// </summary>
    public class InstitutionAnnouncementsRoleTests
    {
        [Theory]
        [InlineData(nameof(InstitutionAnnouncementsController.GetMine))]
        [InlineData(nameof(InstitutionAnnouncementsController.Create))]
        [InlineData(nameof(InstitutionAnnouncementsController.Delete))]
        public void ActionsDeLEtablissement_ExigentLeRoleAvantLaValidation(string action)
        {
            var attr = typeof(InstitutionAnnouncementsController).GetMethod(action)!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.Equal("institution", attr?.Roles);
        }

        [Fact]
        public void LeFilDesEleves_ResteOuvert()
            => Assert.Null(typeof(InstitutionAnnouncementsController).GetMethod(nameof(InstitutionAnnouncementsController.Feed))!
                .GetCustomAttribute<AuthorizeAttribute>()?.Roles);
    }
}
