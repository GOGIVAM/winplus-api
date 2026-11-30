using System;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Décision de Georges (audit des accès du 30/11) : un administrateur ne peut plus neutraliser un autre
    /// administrateur ni le superadministrateur ; seul le superadministrateur agit sur ces comptes.
    /// Le superadministrateur (rôle super_admin en base) est vu comme « admin » partout ailleurs.
    /// </summary>
    public class SuperAdminTests
    {
        private const int Super = 1, AdminA = 2, AdminB = 3, Eleve = 4;

        private static (TestApplicationDbContext Db, AdminUsersController Ctl) Build(int callerId, bool callerIsSuper)
        {
            var db = TestApplicationDbContext.Create($"superadmin-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = Super, Email = "super@t.l", Role = SuperAdmin.Role, IsActive = true },
                new User { Id = AdminA, Email = "a@t.l", Role = "admin", IsActive = true },
                new User { Id = AdminB, Email = "b@t.l", Role = "admin", IsActive = true },
                new User { Id = Eleve, Email = "e@t.l", Role = "student", IsActive = true });
            db.SaveChanges();
            var claims = new[] { new Claim("user_id", callerId.ToString()), new Claim("role", "admin"), new Claim(ClaimTypes.Role, "admin") }.ToList();
            if (callerIsSuper) claims.Add(new Claim(SuperAdmin.ClaimType, "true"));
            var ctl = new AdminUsersController(db, Mock.Of<IEmailService>(), new MemoryCache(new MemoryCacheOptions()),
                NullLogger<AdminUsersController>.Instance, new AdminAuditService(db, NullLogger<AdminAuditService>.Instance))
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
                },
            };
            return (db, ctl);
        }

        private static int Status(IActionResult r) => r switch { ObjectResult o => o.StatusCode ?? 200, StatusCodeResult s => s.StatusCode, _ => 200 };

        [Theory]
        [InlineData(AdminB)]
        [InlineData(Super)]
        public async Task UnAdmin_NeNeutralisePasUnAutreAdminNiLeSuperadmin(int cible)
        {
            var (db, ctl) = Build(AdminA, callerIsSuper: false);
            using (db)
            {
                Assert.Equal(403, Status(await ctl.SetRole(cible.ToString(), new AdminSetRoleRequest { Role = "student" })));
                Assert.Equal(403, Status(await ctl.Suspend(cible.ToString(), new AdminSuspendRequest { Reason = "Comportement abusif constate par la moderation" })));
                Assert.Equal(403, Status(await ctl.SoftDelete(cible.ToString(), "Comportement abusif constate par la moderation")));
                Assert.Equal(403, Status(await ctl.ResetPassword(cible.ToString())));
                Assert.Equal(403, Status(await ctl.RevokeSessions(cible.ToString())));
                var c = db.Users.Single(u => u.Id == cible);
                Assert.True(c.IsActive);
                Assert.False(c.IsDeleted);
            }
        }

        [Fact]
        public async Task UnAdmin_GereToujoursUnCompteOrdinaire()
        {
            var (db, ctl) = Build(AdminA, callerIsSuper: false);
            using (db)
            {
                Assert.NotEqual(403, Status(await ctl.Suspend(Eleve.ToString(), new AdminSuspendRequest { Reason = "Comportement abusif constate par la moderation" })));
                Assert.False(db.Users.Single(u => u.Id == Eleve).IsActive);
            }
        }

        [Fact]
        public async Task LeSuperadmin_PeutSuspendreUnAdmin()
        {
            var (db, ctl) = Build(Super, callerIsSuper: true);
            using (db)
            {
                Assert.NotEqual(403, Status(await ctl.Suspend(AdminB.ToString(), new AdminSuspendRequest { Reason = "Comportement abusif constate par la moderation" })));
                Assert.False(db.Users.Single(u => u.Id == AdminB).IsActive);
            }
        }

        [Fact]
        public void Jeton_DuSuperadmin_PorteAdminEtSonMarqueur()
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["JWT:SecretKey"] = new string('k', 64), ["JWT:Issuer"] = "t", ["JWT:Audience"] = "t",
            }).Build();
            var jwt = new JwtService(config, NullLogger<JwtService>.Instance);

            var t = new JwtSecurityTokenHandler().ReadJwtToken(jwt.GenerateAccessToken(Super, "super@t.l", SuperAdmin.Role));
            Assert.Equal("admin", t.Claims.First(c => c.Type == "role").Value);
            Assert.Equal("true", t.Claims.First(c => c.Type == SuperAdmin.ClaimType).Value);

            var a = new JwtSecurityTokenHandler().ReadJwtToken(jwt.GenerateAccessToken(AdminA, "a@t.l", "admin"));
            Assert.DoesNotContain(a.Claims, c => c.Type == SuperAdmin.ClaimType);
        }

        [Theory]
        [InlineData("super_admin", "admin")]
        [InlineData("admin", "admin")]
        [InlineData("student", "student")]
        [InlineData(null, null)]
        public void RoleVuParLeSite(string? enBase, string? attendu) => Assert.Equal(attendu, SuperAdmin.TokenRole(enBase));
    }
}
