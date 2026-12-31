using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests
{
    /// <summary>Une commission n'est annulée que si la vente n'est pas payée, pas dès qu'une tentative a échoué.</summary>
    public class AffiliateCommissionMaturityTests
    {
        [Theory]
        [InlineData("completed", "confirmed", "failed", "completed")]
        [InlineData("completed", "confirmed", "completed", "failed")]
        [InlineData("completed", "confirmed", "refunded", "completed")]
        [InlineData("completed", "confirmed", "expired", "completed")]
        [InlineData("completed", "reversed", "failed")]
        [InlineData("completed", "reversed", "failed", "refunded")]
        [InlineData("cancelled", "reversed", "completed")]
        [InlineData("failed", "reversed", "failed", "failed")]
        public async Task Une_tentative_echouee_n_annule_pas_la_commission_d_une_vente_payee(string orderStatus, string expected, params string[] payments)
        {
            var name = $"maturite-{Guid.NewGuid()}";
            var root = new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot();
            int id;
            using (var db = TestApplicationDbContext.Create(name, root))
            {
                var referrer = new User { Email = "parrain@t.local", Role = "teacher", IsActive = true };
                var buyer = new User { Email = "eleve@t.local", Role = "student", IsActive = true };
                db.Users.AddRange(referrer, buyer);
                await db.SaveChangesAsync();
                var account = new AffiliateAccount { UserId = referrer.Id, Code = "PARRAIN", CommissionRate = 10, Status = "active" };
                var order = new Order { UserId = buyer.Id, OrderNumber = "ORD-1", TotalAmount = 1000m, Status = orderStatus, PaymentMethod = "notchpay" };
                db.AffiliateAccounts.Add(account);
                db.Orders.Add(order);
                await db.SaveChangesAsync();
                db.Payments.AddRange(payments.Select(s => new Payment { OrderId = order.Id, UserId = buyer.Id, Amount = 1000m, Currency = "XAF", PaymentMethod = "notchpay", Status = s }));
                var commission = new AffiliateCommission
                {
                    AffiliateAccountId = account.Id, OrderId = order.Id, OrderAmount = 1000m, CommissionAmount = 100m,
                    Status = "pending", CreatedAt = DateTime.UtcNow.AddDays(-30),
                };
                db.AffiliateCommissions.Add(commission);
                await db.SaveChangesAsync();
                id = commission.Id;
            }

            var services = new ServiceCollection()
                .AddScoped<ApplicationDbContext>(_ => TestApplicationDbContext.Create(name, root))
                .AddScoped<IWalletService>(p => new WalletService(p.GetRequiredService<ApplicationDbContext>(), NullLogger<WalletService>.Instance))
                .BuildServiceProvider();
            await new AffiliateCommissionMaturityService(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<AffiliateCommissionMaturityService>.Instance)
                .MatureCommissionsAsync(CancellationToken.None);

            using var check = TestApplicationDbContext.Create(name, root);
            Assert.Equal(expected, (await check.AffiliateCommissions.SingleAsync(c => c.Id == id)).Status);
        }
    }
}
