using System;
using System.IO;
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
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Plan UUID, lot 2b-1 (comptes) : identifiant public des comptes, routes d'administration en double forme,
    /// contrôles inchangés (superadministrateur, dernier admin, comptes supprimés).
    /// </summary>
    public class PublicIdAccountsTests
    {
        private const int Admin = 1, Eleve = 2, AutreAdmin = 3, Supprime = 4;

        private static (TestApplicationDbContext Db, AdminUsersController Ctl) Build(bool superAdmin = false)
        {
            var db = TestApplicationDbContext.Create($"pidacc-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = Admin, Email = "admin@t.l", Role = "admin", IsActive = true },
                new User { Id = Eleve, Email = "eleve@t.l", Role = "student", IsActive = true },
                new User { Id = AutreAdmin, Email = "admin2@t.l", Role = "admin", IsActive = true },
                new User { Id = Supprime, Email = "parti@t.l", Role = "student", IsActive = false, IsDeleted = true });
            db.SaveChanges();
            var claims = new[] { new Claim("user_id", Admin.ToString()), new Claim("role", "admin"), new Claim(ClaimTypes.Role, "admin") }.ToList();
            if (superAdmin) claims.Add(new Claim(SuperAdmin.ClaimType, "true"));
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
        private const string Motif = "Comportement abusif constate par la moderation";

        [Fact]
        public async Task Suspension_ParUuid_CommeParEntier()
        {
            var (db, ctl) = Build();
            using (db)
            {
                var uuid = db.Users.Single(u => u.Id == Eleve).PublicId.ToString();
                Assert.Equal(200, Status(await ctl.Suspend(uuid, new AdminSuspendRequest { Reason = Motif })));
                Assert.False(db.Users.Single(u => u.Id == Eleve).IsActive);
            }
        }

        [Fact]
        public async Task GardeSuperadmin_ToujoursAppliqueeParUuid()
        {
            var (db, ctl) = Build(superAdmin: false);
            using (db)
            {
                var uuid = db.Users.Single(u => u.Id == AutreAdmin).PublicId.ToString();
                Assert.Equal(403, Status(await ctl.Suspend(uuid, new AdminSuspendRequest { Reason = Motif })));
                Assert.True(db.Users.Single(u => u.Id == AutreAdmin).IsActive);
            }
        }

        [Fact]
        public async Task CompteSupprime_RetrouveParUuidCommeParEntier()
        {
            var (db, ctl) = Build();
            using (db)
            {
                var uuid = (await db.Users.IgnoreQueryFiltersAsList()).Single(u => u.Id == Supprime).PublicId.ToString();
                var parEntier = Status(await ctl.Reactivate(Supprime.ToString(), new AdminReasonRequest { Reason = Motif }));
                var (db2, ctl2) = Build();
                using (db2)
                {
                    var uuid2 = (await db2.Users.IgnoreQueryFiltersAsList()).Single(u => u.Id == Supprime).PublicId.ToString();
                    var parUuid = Status(await ctl2.Reactivate(uuid2, new AdminReasonRequest { Reason = Motif }));
                    Assert.Equal(parEntier, parUuid); // même règle, quelle que soit la forme de l'identifiant
                }
            }
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task ReferenceInvalideOuInconnue_404(string reference)
        {
            var (db, ctl) = Build();
            using (db)
                Assert.IsType<NotFoundResult>(await ctl.GetOne(reference));
        }

        [Fact]
        public void MigrationSql_DoteUsers()
        {
            string? path = null;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_2b1_Comptes.sql");
                if (File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            Assert.Contains("SELECT winplus_ensure_public_id('Users');", File.ReadAllText(path!));
            Assert.True(string.CompareOrdinal("SQL_PublicId_2a_Commandes.sql", "SQL_PublicId_2b1_Comptes.sql") < 0);
        }
    }

    internal static class UsersQueryTestExtensions
    {
        public static Task<System.Collections.Generic.List<User>> IgnoreQueryFiltersAsList(this Microsoft.EntityFrameworkCore.DbSet<User> users)
            => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(users));
    }
}
