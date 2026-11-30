using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Repositories;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Plan UUID, lot 2a (commandes et paiements) : identifiant public à côté de l'entier, routes en double forme,
    /// contrôles d'accès inchangés (l'uuid d'une commande d'autrui reste refusé).
    /// </summary>
    public class PublicIdOrdersTests
    {
        private const int Acheteur = 10, Autre = 11;

        private static (TestApplicationDbContext Db, Order O) Seed()
        {
            var db = TestApplicationDbContext.Create($"pidord-{Guid.NewGuid()}");
            db.Users.AddRange(
                new User { Id = Acheteur, Email = "a@t.l", Role = "student" },
                new User { Id = Autre, Email = "b@t.l", Role = "student" });
            var order = new Order { Id = 115, OrderNumber = "WP-115", UserId = Acheteur, Status = "completed", TotalAmount = 1000 };
            db.Orders.Add(order);
            db.SaveChanges();
            return (db, order);
        }

        private static OrdersController Orders(ApplicationDbContext db, int userId)
        {
            var orderService = new OrderService(
                new OrderRepository(db, NullLogger<OrderRepository>.Instance),
                new CartRepository(db, NullLogger<CartRepository>.Instance),
                new SubjectRepository(db, NullLogger<SubjectRepository>.Instance),
                new PromoCodeService(db, NullLogger<PromoCodeService>.Instance),
                db, NullLogger<OrderService>.Instance);
            var controller = new OrdersController(orderService, NullLogger<OrdersController>.Instance, db,
                new Mock<IPdfService>().Object, new Mock<ITeacherService>().Object, new Mock<IAffiliateService>().Object,
                new WalletService(db, NullLogger<WalletService>.Instance), new Mock<IPaymentService>().Object,
                promoCodes: new PromoCodeService(db, NullLogger<PromoCodeService>.Instance));
            return CourseSales97bTests.Controller(controller, userId, "student");
        }

        private static JsonElement Body(IActionResult r) =>
            JsonDocument.Parse(JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(r).Value,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles })).RootElement;

        [Fact]
        public async Task Commande_ParEntierEtParUuid_MemeCommandeAvecPublicId()
        {
            var (db, o) = Seed();
            using (db)
            {
                var parEntier = Body(await Orders(db, Acheteur).GetOrderById("115"));
                var parUuid = Body(await Orders(db, Acheteur).GetOrderById(o.PublicId.ToString()));
                Assert.Equal(115, parUuid.GetProperty("id").GetInt32());
                Assert.Equal(o.PublicId, parUuid.GetProperty("publicId").GetGuid());
                Assert.Equal(parEntier.GetProperty("publicId").GetGuid(), parUuid.GetProperty("publicId").GetGuid());
            }
        }

        [Fact]
        public async Task Commande_DAutrui_ParUuid_ResteRefusee()
        {
            var (db, o) = Seed();
            using (db)
            {
                var r = await Orders(db, Autre).GetOrderById(o.PublicId.ToString());
                Assert.Equal(403, Assert.IsType<ObjectResult>(r).StatusCode);
            }
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
        public async Task Commande_ReferenceInvalideOuInconnue_404(string reference)
        {
            var (db, _) = Seed();
            using (db)
                Assert.IsType<NotFoundResult>(await Orders(db, Acheteur).GetOrderById(reference));
        }

        [Fact]
        public void NouveauPaiement_RecoitUnIdentifiantPublic()
        {
            Assert.NotEqual(Guid.Empty, new Payment().PublicId);
            Assert.NotEqual(new Payment().PublicId, new Payment().PublicId);
        }

        [Fact]
        public void MigrationSql_DoteOrdersEtPayments()
        {
            string? path = null;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null && path == null; d = d.Parent)
            {
                var c = Path.Combine(d.FullName, "dotnet", "Migrations", "SQL_PublicId_2a_Commandes.sql");
                if (File.Exists(c)) path = c;
            }
            Assert.NotNull(path);
            var sql = File.ReadAllText(path!);
            Assert.Contains("SELECT winplus_ensure_public_id('Orders');", sql);
            Assert.Contains("SELECT winplus_ensure_public_id('Payments');", sql);
            Assert.True(string.CompareOrdinal("SQL_PublicId_1_Catalogue.sql", "SQL_PublicId_2a_Commandes.sql") < 0);
        }
    }
}
