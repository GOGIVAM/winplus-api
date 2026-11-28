using System;
using System.Threading.Tasks;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Repositories;
using Backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Audit des accès du 28/11/2026 : montant d'un paiement choisi par le client,
    /// paiement lancé sans compte sur la commande d'un autre, paiement « invité »
    /// lisible par tous, commande soldée par la consultation du statut malgré un
    /// écart de montant.
    /// </summary>
    public class PaymentAccessAuditTests
    {
        private static readonly InMemoryDatabaseRoot Root = new();
        private readonly string _dbName = $"pay-audit-{Guid.NewGuid()}";
        private readonly Mock<INotchPayService> _notchPay = new();
        private readonly Mock<IOrderService> _orders = new();
        private const int Owner = 9701, Other = 9702, OrderId = 9750;

        public PaymentAccessAuditTests()
        {
            using var db = Fresh();
            db.Users.AddRange(new User { Id = Owner, Email = "o@test.local", Role = "student", IsActive = true },
                              new User { Id = Other, Email = "x@test.local", Role = "student", IsActive = true });
            db.Orders.Add(new Order { Id = OrderId, UserId = Owner, OrderNumber = "CMD-AUDIT", TotalAmount = 10000m, Status = "pending", PaymentMethod = "orange_money" });
            db.SaveChanges();
            _orders.Setup(o => o.GetOrderByIdAsync(OrderId)).ReturnsAsync(() => Fresh().Orders.AsNoTracking().First(o => o.Id == OrderId));
            _notchPay.Setup(n => n.InitiatePaymentAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<int>(), It.IsAny<string>(),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new NotchPayInitiateResponse());
        }

        private TestApplicationDbContext Fresh() => TestApplicationDbContext.Create(_dbName, Root);

        private PaymentService Service(ApplicationDbContext db) =>
            new(new PaymentRepository(db), _orders.Object, _notchPay.Object, new Mock<IUserService>().Object,
                new Mock<INtfyService>().Object, new Mock<IEmailService>().Object, new Mock<IAffiliateService>().Object,
                new Mock<ISubscriptionActivationService>().Object, db, NullLogger<PaymentService>.Instance,
                new WalletService(db, NullLogger<WalletService>.Instance), new Mock<IPromoCodeService>().Object);

        private static InitiatePaymentRequest Req(decimal amount) => new() { OrderId = OrderId, Amount = amount, Phone = "+237690000000" };

        [Fact]
        public async Task Le_montant_envoye_par_le_client_est_remplace_par_celui_de_la_commande()
        {
            using var db = Fresh();
            var res = await Service(db).InitiateNotchPayAsync(Owner, Req(100m));
            _notchPay.Verify(n => n.InitiatePaymentAsync(It.IsAny<string>(), 10000m, OrderId, It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Once);
            Assert.Equal(10000m, (await Fresh().Payments.AsNoTracking().FirstAsync(p => p.Id == res.PaymentId)).Amount);
        }

        [Fact]
        public async Task Sans_compte_ou_pour_la_commande_d_un_autre_le_paiement_est_refuse()
        {
            using var db = Fresh();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(db).InitiateNotchPayAsync(null, Req(10000m)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(db).InitiateNotchPayAsync(Other, Req(10000m)));
            _notchPay.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task Un_paiement_sans_compte_n_est_lisible_que_par_l_admin()
        {
            using var db = Fresh();
            db.Payments.Add(new Payment { Id = 9760, OrderId = OrderId, UserId = null, GuestEmail = "g@test.local", Amount = 10000m, Currency = "XAF", PaymentMethod = "notchpay", PhoneNumber = "+237690000001", Status = "failed" });
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(db).GetPaymentStatusAsync(9760, null, false));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service(db).GetPaymentStatusAsync(9760, Other, false));
            Assert.NotNull(await Service(db).GetPaymentStatusAsync(9760, null, true));
        }

        [Fact]
        public async Task La_consultation_du_statut_ne_solde_pas_une_commande_payee_au_mauvais_montant()
        {
            using var db = Fresh();
            // Paiement forgé avant le correctif : 100 XAF pour une commande de 10 000 XAF.
            db.Payments.Add(new Payment { Id = 9761, OrderId = OrderId, UserId = Owner, Amount = 100m, Currency = "XAF", PaymentMethod = "notchpay", Status = "pending", NotchpayReference = "ref-audit" });
            await db.SaveChangesAsync();
            _notchPay.Setup(n => n.GetTransactionStatusAsync("ref-audit"))
                .ReturnsAsync(new NotchPayTransaction { Status = "complete", Amount = 100m, Currency = "XAF" });

            var status = await Service(db).GetPaymentStatusAsync(9761, Owner, false);

            Assert.Equal("pending", status.Status);
            Assert.Equal("pending", (await Fresh().Orders.AsNoTracking().FirstAsync(o => o.Id == OrderId)).Status);
            _orders.Verify(o => o.UpdateOrderStatusAsync(It.IsAny<int>(), It.IsAny<string>()), Times.Never);
        }
    }
}
