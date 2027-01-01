using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Repositories;
using Backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Services réels du paiement (commande, portefeuille, abonnement, code promo) derrière un conteneur DI,
    /// comme en production ; seuls NotchPay, les notifications, l'e-mail et l'affiliation sont simulés.
    /// </summary>
    internal sealed class PaymentReconciliationWorld
    {
        public readonly Mock<INotchPayService> NotchPay = new();
        public readonly Mock<INtfyService> Ntfy = new();
        public readonly Mock<IEmailService> Email = new();
        public readonly PaymentStartupGate Gate = new();
        private readonly ServiceProvider _services;
        private readonly Func<ApplicationDbContext> _context;

        public PaymentReconciliationWorld(Func<ApplicationDbContext> context)
        {
            _context = context;
            var s = new ServiceCollection();
            s.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
            s.AddScoped(_ => context());
            s.AddSingleton(NotchPay.Object);
            s.AddSingleton(Ntfy.Object);
            var users = new Mock<IUserService>();
            users.Setup(u => u.GetUserByIdAsync(It.IsAny<int>())).ReturnsAsync((int id) => { using var db = context(); return db.Users.AsNoTracking().FirstOrDefault(u => u.Id == id); });
            s.AddSingleton(users.Object);
            s.AddSingleton(Email.Object);
            s.AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
            s.AddScoped<IAffiliateService, AffiliateService>();
            s.AddSingleton(new Mock<ISubscriptionPaymentFailureAlerts>().Object);
            s.AddScoped<IPaymentRepository, PaymentRepository>();
            s.AddScoped<IOrderRepository, OrderRepository>();
            s.AddScoped<ICartRepository, CartRepository>();
            s.AddScoped<ISubjectRepository, SubjectRepository>();
            s.AddScoped<IPromoCodeService, PromoCodeService>();
            s.AddScoped<IOrderService, OrderService>();
            s.AddScoped<IWalletService, WalletService>();
            s.AddScoped<ISubscriptionActivationService, SubscriptionActivationService>();
            s.AddScoped<IPaymentService, PaymentService>();
            _services = s.BuildServiceProvider();
        }

        public ApplicationDbContext Db() => _context();

        public Task ReconcileAsync() =>
            new PaymentReconciliationService(_services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<PaymentReconciliationService>.Instance, Gate).ReconcileAsync(CancellationToken.None);

        public PaymentExpirationService Expiration() =>
            new(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<PaymentExpirationService>.Instance, Gate);

        public Task ExpireAsync() => Expiration().RunOnceAsync(CancellationToken.None);

        public void ProviderIsDown(string reference) =>
            NotchPay.Setup(n => n.GetTransactionStatusAsync(reference)).ThrowsAsync(new System.Net.Http.HttpRequestException("indisponible"));

        public int AdminAlerts(string title) => Ntfy.Invocations.Count(i => i.Method.Name == "PublishAdminAsync" && ((string)i.Arguments[0]).Contains(title));
        public string LastAdminMessage() => (string)Ntfy.Invocations.Last(i => i.Method.Name == "PublishAdminAsync").Arguments[1];
        public int Emails() => Email.Invocations.Count(i => i.Method.Name == "SendPaymentConfirmationAsync");
        public int ClientMessages() => Ntfy.Invocations.Count(i => i.Method.Name == "PublishAsync");

        public async Task EditAsync(Purchase p, Action<Payment, Order> edit)
        {
            using var db = Db();
            var payment = await db.Payments.Include(x => x.Order).FirstAsync(x => x.Id == p.PaymentId);
            edit(payment, payment.Order!);
            await db.SaveChangesAsync();
        }

        /// <summary>Autre tentative de paiement sur la même commande.</summary>
        public async Task AddPaymentAsync(Purchase p, string status, string? reference = null)
        {
            using var db = Db();
            db.Payments.Add(new Payment { OrderId = p.OrderId, UserId = p.BuyerId, Amount = 1000m, Currency = "XAF", PaymentMethod = "notchpay", Status = status, NotchpayReference = reference });
            await db.SaveChangesAsync();
        }

        /// <summary>Code de parrainage (10 %) posé sur la commande.</summary>
        public async Task ReferAsync(Purchase p)
        {
            using var db = Db();
            var code = $"AFF{p.OrderId}";
            db.AffiliateAccounts.Add(new AffiliateAccount { UserId = p.AuthorId, Code = code, CommissionRate = 10, Status = "active" });
            (await db.Orders.FirstAsync(o => o.Id == p.OrderId)).ReferralCode = code;
            await db.SaveChangesAsync();
        }

        public async Task<bool> WebhookAsync(string eventId, string reference, string status, decimal amount)
        {
            using var scope = _services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IPaymentService>().HandleNotchPayWebhookAsync(eventId, "payment",
                new NotchPayWebhookTransaction { Reference = reference, Status = status, Amount = amount, Currency = "XAF" });
        }

        public async Task<PaymentStatusResponse> StatusAsync(int paymentId, int userId)
        {
            using var scope = _services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IPaymentService>().GetPaymentStatusAsync(paymentId, userId, false);
        }

        public void ProviderSays(string reference, string status, decimal? amount, string currency = "XAF") =>
            NotchPay.Setup(n => n.GetTransactionStatusAsync(reference))
                .ReturnsAsync(() => new NotchPayTransaction { Reference = reference, Status = status, Amount = amount, Currency = currency });

        public void VerifyAdminAlerts(Times times) =>
            Ntfy.Verify(n => n.PublishAdminAsync("Écart de montant sur un paiement", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>()), times);

        public sealed record Purchase(int OrderId, int PaymentId, int BuyerId, int AuthorId, int ItemId, int PromoId, string Reference);

        /// <summary>Achat d'une épreuve (1 000 XAF, code promo rattaché) dont le paiement Mobile Money est lancé.</summary>
        public async Task<Purchase> SeedPurchaseAsync(string paymentStatus = "pending", string orderStatus = "pending", bool guest = false)
        {
            var tag = Guid.NewGuid().ToString("N")[..8];
            using var db = Db();
            var author = new User { Email = $"auteur-{tag}@t.local", Role = "teacher", IsActive = true, FirstName = "A", LastName = "T" };
            var buyer = new User { Email = $"eleve-{tag}@t.local", Role = "student", IsActive = true, FirstName = "E", LastName = "L" };
            db.Users.AddRange(author, buyer);
            await db.SaveChangesAsync();
            var subject = new Subject { Title = $"BAC {tag}", Price = 1000m, IsPublished = true, AuthorUserId = author.Id, PlatformCommissionRate = 0.2m };
            var promo = new PromoCode { Code = $"P{tag}".ToUpperInvariant(), DiscountType = "percentage", DiscountValue = 10, IsActive = true, ValidFrom = DateTime.UtcNow.AddDays(-1), CreatedBy = author.Id };
            db.Subjects.Add(subject);
            db.PromoCodes.Add(promo);
            await db.SaveChangesAsync();
            var order = new Order
            {
                UserId = guest ? null : buyer.Id, GuestEmail = guest ? $"invite-{tag}@t.local" : null, OrderNumber = $"ORD-{tag}", TotalAmount = 1000m,
                Status = orderStatus, PaymentMethod = "notchpay", PromoCode = guest ? null : promo.Code,
            };
            order.Items.Add(new OrderItem { SubjectId = subject.Id, PriceAtPurchase = 1000m });
            db.Orders.Add(order);
            await db.SaveChangesAsync();
            var payment = new Payment
            {
                OrderId = order.Id, UserId = order.UserId, GuestEmail = order.GuestEmail, Amount = 1000m, Currency = "XAF", PaymentMethod = "notchpay",
                Status = paymentStatus, NotchpayReference = $"ref-{tag}", CompletedAt = paymentStatus == "completed" ? DateTime.UtcNow.AddHours(-8) : null,
            };
            db.Payments.Add(payment);
            await db.SaveChangesAsync();
            ProviderSays(payment.NotchpayReference, "complete", 1000m);
            return new Purchase(order.Id, payment.Id, buyer.Id, author.Id, order.Items.First().Id, promo.Id, payment.NotchpayReference);
        }

        /// <summary>Commande d'abonnement mensuel (grille versionnée) payée par Mobile Money.</summary>
        public async Task<Purchase> SeedSubscriptionAsync(string paymentStatus = "pending")
        {
            var p = await SeedPurchaseAsync(paymentStatus);
            using var db = Db();
            var plan = new PricingPlan { Name = "Standard", Category = "students", Audience = "student", PlanKey = $"k-{p.Reference}", Price = 1000m, Currency = "XAF" };
            plan.Versions.Add(new PlanVersion { VersionNumber = 1, Status = PlanVersionStatus.Published, PublishedAt = DateTime.UtcNow.AddDays(-1), ExistingSubscribersFrom = DateTime.UtcNow.AddDays(-1) });
            db.PricingPlans.Add(plan);
            await db.SaveChangesAsync();
            var order = await db.Orders.Include(o => o.Items).FirstAsync(o => o.Id == p.OrderId);
            db.OrderItems.RemoveRange(order.Items);
            order.Notes = $"subscription:{plan.Id}:monthly";
            await db.SaveChangesAsync();
            return p;
        }

        public async Task AssertOpenedOnceAsync(Purchase p, bool promo = true)
        {
            using var db = Db();
            Assert.Equal("completed", (await db.Payments.AsNoTracking().SingleAsync(x => x.Id == p.PaymentId)).Status);
            Assert.Equal("completed", (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.OrderId)).Status);
            Assert.Equal(800m, (await db.WalletTransactions.AsNoTracking().SingleAsync(t => t.OwnerId == p.AuthorId && t.EntryType == WalletEntryTypes.CatalogSale)).Amount);
            Assert.Equal(200m, (await db.WalletTransactions.AsNoTracking().SingleAsync(t => t.SourceId == p.ItemId && t.EntryType == WalletEntryTypes.PlatformCommission)).Amount);
            Assert.Equal(promo ? 1 : 0, await db.PromoCodeUsages.CountAsync(u => u.OrderId == p.OrderId));
            Assert.Equal(promo ? 1 : 0, (await db.PromoCodes.AsNoTracking().SingleAsync(c => c.Id == p.PromoId)).UsageCount);
        }

        public async Task AssertNotOpenedAsync(Purchase p, string paymentStatus, string orderStatus)
        {
            using var db = Db();
            Assert.Equal(paymentStatus, (await db.Payments.AsNoTracking().SingleAsync(x => x.Id == p.PaymentId)).Status);
            Assert.Equal(orderStatus, (await db.Orders.AsNoTracking().SingleAsync(x => x.Id == p.OrderId)).Status);
            Assert.False(await db.WalletTransactions.AnyAsync(t => t.OwnerId == p.AuthorId));
            Assert.False(await db.PromoCodeUsages.AnyAsync(u => u.OrderId == p.OrderId));
        }
    }

    /// <summary>
    /// 31/12 : le rapprochement passait un paiement à « completed » sans ouvrir la commande ni comparer le montant.
    /// Un client payait pendant l'arrêt de nuit et n'avait jamais son contenu.
    /// </summary>
    public class PaymentReconciliationTests
    {
        private static readonly InMemoryDatabaseRoot Root = new();
        private readonly PaymentReconciliationWorld _w;

        public PaymentReconciliationTests()
        {
            var name = $"rappro-{Guid.NewGuid()}";
            _w = new PaymentReconciliationWorld(() => TestApplicationDbContext.Create(name, Root));
        }

        [Fact]
        public async Task Un_paiement_confirme_sans_notification_ouvre_la_commande_une_seule_fois()
        {
            var p = await _w.SeedPurchaseAsync();
            await _w.ReconcileAsync();
            await _w.AssertOpenedOnceAsync(p);

            await _w.ReconcileAsync();
            Assert.True(await _w.WebhookAsync("evt-tardif", p.Reference, "complete", 1000m));
            await _w.AssertOpenedOnceAsync(p);
        }

        [Fact]
        public async Task Un_paiement_deja_confirme_dont_la_commande_est_restee_en_attente_est_repris()
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "completed");
            var confirmedAt = (await _w.Db().Payments.AsNoTracking().SingleAsync(x => x.Id == p.PaymentId)).CompletedAt;
            await _w.ReconcileAsync();
            await _w.ReconcileAsync();
            await _w.AssertOpenedOnceAsync(p);
            Assert.Equal(confirmedAt, (await _w.Db().Payments.AsNoTracking().SingleAsync(x => x.Id == p.PaymentId)).CompletedAt);
        }

        [Theory]
        [InlineData("pending", 400, "XAF")]
        [InlineData("completed", 400, "XAF")]
        [InlineData("pending", 1000, "EUR")]
        public async Task Un_montant_ou_une_devise_differents_n_ouvrent_rien_et_alertent_une_fois(string paymentStatus, int amount, string currency)
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus);
            _w.ProviderSays(p.Reference, "complete", amount, currency);
            await _w.ReconcileAsync();
            await _w.ReconcileAsync();
            await _w.AssertNotOpenedAsync(p, paymentStatus, "pending");
            _w.VerifyAdminAlerts(Times.Once());
        }

        [Fact]
        public async Task Un_paiement_confirme_que_NotchPay_ne_confirme_plus_n_ouvre_rien()
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "completed");
            _w.ProviderSays(p.Reference, "failed", 1000m);
            await _w.ReconcileAsync();
            await _w.AssertNotOpenedAsync(p, "completed", "pending");
        }

        [Theory]
        [InlineData("cancelled")]
        [InlineData("refunded")]
        public async Task Une_commande_annulee_ou_remboursee_puis_payee_reste_fermee(string orderStatus)
        {
            var p = await _w.SeedPurchaseAsync(orderStatus: orderStatus);
            await _w.ReconcileAsync();
            // Encaissement constaté, sans accès : OrderStatusRules.BlocksAutomaticTransition (audit du 30/11).
            await _w.AssertNotOpenedAsync(p, "completed", orderStatus);
        }

        [Fact]
        public async Task Une_commande_echouee_dont_un_paiement_en_cours_aboutit_est_ouverte()
        {
            var p = await _w.SeedPurchaseAsync(orderStatus: "failed");
            await _w.ReconcileAsync();
            await _w.AssertOpenedOnceAsync(p);
        }

        [Fact]
        public async Task Un_paiement_expire_n_est_plus_interroge_mais_sa_notification_ouvre_la_commande()
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "expired", orderStatus: "failed");
            await _w.ReconcileAsync();
            await _w.AssertNotOpenedAsync(p, "expired", "failed");
            Assert.True(await _w.WebhookAsync("evt-expire", p.Reference, "complete", 1000m));
            await _w.AssertOpenedOnceAsync(p);
        }

        [Fact]
        public async Task Un_paiement_sans_compte_ouvre_la_commande_invitee()
        {
            var p = await _w.SeedPurchaseAsync(guest: true);
            await _w.ReconcileAsync();
            await _w.AssertOpenedOnceAsync(p, promo: false);
        }

        [Theory]
        [InlineData("pending")]
        [InlineData("completed")]
        public async Task Un_abonnement_paye_est_active_une_seule_fois(string paymentStatus)
        {
            var p = await _w.SeedSubscriptionAsync(paymentStatus);
            await _w.ReconcileAsync();
            await _w.ReconcileAsync();
            await _w.WebhookAsync("evt-abo", p.Reference, "complete", 1000m);
            var sub = await _w.Db().Subscriptions.AsNoTracking().SingleAsync(s => s.UserId == p.BuyerId);
            Assert.Equal(p.OrderId, sub.OrderId);
            Assert.Equal(0, sub.RenewalCount);
            Assert.InRange(sub.EndDate!.Value, DateTime.UtcNow.AddDays(27), DateTime.UtcNow.AddDays(32));
        }

        [Fact]
        public async Task Une_panne_sur_un_paiement_n_empeche_pas_les_autres()
        {
            var broken = await _w.SeedPurchaseAsync();
            var ok = await _w.SeedPurchaseAsync();
            _w.NotchPay.Setup(n => n.GetTransactionStatusAsync(broken.Reference)).ThrowsAsync(new System.Net.Http.HttpRequestException("indisponible"));
            await _w.ReconcileAsync();
            await _w.AssertNotOpenedAsync(broken, "pending", "pending");
            await _w.AssertOpenedOnceAsync(ok);
        }

        [Fact]
        public async Task Une_notification_en_attente_tardive_ne_defait_pas_un_paiement_confirme()
        {
            var p = await _w.SeedPurchaseAsync();
            await _w.ReconcileAsync();
            _w.Ntfy.Invocations.Clear();
            await _w.WebhookAsync("evt-retard", p.Reference, "pending", 1000m);
            await _w.AssertOpenedOnceAsync(p);
            Assert.Empty(_w.Ntfy.Invocations);
        }
    }

    /// <summary>Expiration, vérification tardive, commandes annulées, messages : suite du même défaut (31/12).</summary>
    public class PaymentLateConfirmationTests
    {
        private static readonly InMemoryDatabaseRoot Root = new();
        private readonly PaymentReconciliationWorld _w;

        public PaymentLateConfirmationTests()
        {
            var name = $"tardif-{Guid.NewGuid()}";
            _w = new PaymentReconciliationWorld(() => TestApplicationDbContext.Create(name, Root));
        }

        private static void Age(Payment p, double hours)
        {
            p.InitiatedAt = p.CreatedAt = DateTime.UtcNow.AddHours(-hours);
            p.ExpiresAt = p.InitiatedAt.AddHours(1);
        }

        private async Task<string> StatusesAsync(PaymentReconciliationWorld.Purchase p)
        {
            using var db = _w.Db();
            var x = await db.Payments.AsNoTracking().Include(q => q.Order).SingleAsync(q => q.Id == p.PaymentId);
            return $"{x.Status}/{x.Order!.Status}";
        }

        // ── (a) Expiration ───────────────────────────────────────────────

        [Fact]
        public async Task Un_paiement_valide_chez_NotchPay_est_ouvert_au_lieu_d_expirer()
        {
            var p = await _w.SeedPurchaseAsync();
            await _w.EditAsync(p, (x, _) => Age(x, 2));
            await _w.ExpireAsync();
            await _w.AssertOpenedOnceAsync(p);
        }

        [Fact]
        public async Task NotchPay_muet_le_paiement_attend_puis_expire_avec_une_seule_alerte()
        {
            var p = await _w.SeedPurchaseAsync();
            _w.ProviderIsDown(p.Reference);
            await _w.EditAsync(p, (x, _) => Age(x, 10));
            await _w.ExpireAsync();
            Assert.Equal("pending/pending", await StatusesAsync(p));
            Assert.Equal(0, _w.AdminAlerts("non vérifié"));

            await _w.EditAsync(p, (x, _) => Age(x, 26));
            await _w.ExpireAsync();
            await _w.ExpireAsync();
            Assert.Equal("expired/failed", await StatusesAsync(p));
            Assert.Equal(1, _w.AdminAlerts("non vérifié"));

            // NotchPay répond de nouveau : la vérification tardive ouvre la commande.
            _w.ProviderSays(p.Reference, "complete", 1000m);
            await _w.ExpireAsync();
            await _w.AssertOpenedOnceAsync(p);
        }

        [Fact]
        public async Task Un_paiement_non_valide_expire_comme_avant()
        {
            var p = await _w.SeedPurchaseAsync();
            _w.ProviderSays(p.Reference, "pending", 1000m);
            await _w.EditAsync(p, (x, _) => Age(x, 2));
            await _w.ExpireAsync();
            Assert.Equal("expired/failed", await StatusesAsync(p));
        }

        [Fact]
        public async Task Un_paiement_relance_n_expire_pas_avant_sa_nouvelle_echeance()
        {
            var p = await _w.SeedPurchaseAsync();
            _w.ProviderSays(p.Reference, "pending", 1000m);
            await _w.EditAsync(p, (x, _) => { Age(x, 5); x.ExpiresAt = DateTime.UtcNow.AddMinutes(50); });
            await _w.ExpireAsync();
            Assert.Equal("pending/pending", await StatusesAsync(p));
        }

        [Theory]
        [InlineData(20, true)]
        [InlineData(60, false)]
        public async Task Un_paiement_expire_puis_valide_est_repris_pendant_48_heures(int hours, bool opened)
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "expired", orderStatus: "failed");
            await _w.EditAsync(p, (x, _) => Age(x, hours));
            await _w.ExpireAsync();
            await _w.ExpireAsync();
            if (opened) await _w.AssertOpenedOnceAsync(p);
            else await _w.AssertNotOpenedAsync(p, "expired", "failed");
        }

        [Fact]
        public async Task Une_part_solde_deja_restituee_n_ouvre_pas_la_commande_a_prix_reduit()
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "expired", orderStatus: "failed");
            await _w.EditAsync(p, (x, o) => { Age(x, 20); x.Amount = 600m; });
            _w.ProviderSays(p.Reference, "complete", 600m);
            using (var db = _w.Db())
            {
                var wallet = new WalletService(db, NullLogger<WalletService>.Instance);
                var debit = await wallet.PostAsync(new WalletEntry(p.BuyerId, WalletEntryTypes.BalancePurchase, -400m, WalletService.BalancePurchaseKey(p.OrderId), "Part solde"));
                await wallet.ReverseAsync(debit.Id, "Restituée");
            }
            await _w.ExpireAsync();
            await _w.ExpireAsync();
            await _w.AssertNotOpenedAsync(p, "expired", "failed");
            Assert.Equal(1, _w.AdminAlerts("Écart de montant"));
        }

        [Theory]
        [InlineData("pending", "pending")]
        [InlineData("expired", "failed")]
        public async Task La_notification_refuse_aussi_une_commande_dont_la_part_solde_a_ete_rendue(string payment, string order)
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: payment, orderStatus: order);
            await _w.EditAsync(p, (x, o) => x.Amount = 600m);
            using (var db = _w.Db())
            {
                var wallet = new WalletService(db, NullLogger<WalletService>.Instance);
                var debit = await wallet.PostAsync(new WalletEntry(p.BuyerId, WalletEntryTypes.BalancePurchase, -400m, WalletService.BalancePurchaseKey(p.OrderId), "Part solde"));
                await wallet.ReverseAsync(debit.Id, "Restituée");
            }
            await _w.WebhookAsync("evt-1", p.Reference, "complete", 600m);
            await _w.WebhookAsync("evt-2", p.Reference, "complete", 600m);
            await _w.AssertNotOpenedAsync(p, payment, order);
            Assert.Equal(1, _w.AdminAlerts("Écart de montant"));
        }

        // ── (b) Commande échouée ou close alors que l'argent est encaissé ──

        [Theory]
        [InlineData("failed", true)]
        [InlineData("cancelled", false)]
        [InlineData("refunded", false)]
        public async Task Un_encaissement_dont_la_commande_a_echoue_par_expiration_est_repris(string orderStatus, bool opened)
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "completed", orderStatus: orderStatus);
            await _w.AddPaymentAsync(p, "expired");
            await _w.ReconcileAsync();
            await _w.ReconcileAsync();
            if (opened) await _w.AssertOpenedOnceAsync(p);
            else await _w.AssertNotOpenedAsync(p, "completed", orderStatus);
        }

        [Fact]
        public async Task La_cloture_et_l_expiration_ne_ferment_pas_une_commande_encaissee()
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "completed");
            await _w.AddPaymentAsync(p, "expired");
            await _w.ExpireAsync();
            Assert.Equal("completed/pending", await StatusesAsync(p));

            var q = await _w.SeedPurchaseAsync(paymentStatus: "completed");
            await _w.AddPaymentAsync(q, "pending", "ref-second");
            _w.ProviderSays("ref-second", "failed", null);
            await _w.ReconcileAsync();
            await _w.AssertOpenedOnceAsync(q);
        }

        [Fact]
        public async Task Au_demarrage_rien_n_est_clos_avant_le_premier_rapprochement()
        {
            var stale = await _w.SeedPurchaseAsync(paymentStatus: "failed");
            var service = _w.Expiration();
            await service.StartAsync(CancellationToken.None);
            await Task.Delay(300);
            Assert.Equal("failed/pending", await StatusesAsync(stale));

            await _w.ReconcileAsync();
            for (var i = 0; i < 100 && await StatusesAsync(stale) != "failed/failed"; i++) await Task.Delay(50);
            Assert.Equal("failed/failed", await StatusesAsync(stale));
            await service.StopAsync(CancellationToken.None);
        }

        // ── (c) Commande annulée puis payée ───────────────────────────────

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Une_commande_annulee_puis_payee_alerte_une_fois_sans_ouvrir_ni_rembourser(bool byWebhook)
        {
            var p = await _w.SeedPurchaseAsync(orderStatus: "cancelled");
            await _w.ReferAsync(p);
            if (byWebhook) await _w.WebhookAsync("evt-1", p.Reference, "complete", 1000m);
            await _w.ReconcileAsync();
            await _w.ReconcileAsync();
            await _w.WebhookAsync("evt-2", p.Reference, "complete", 1000m);

            await _w.AssertNotOpenedAsync(p, "completed", "cancelled");
            Assert.Equal(1, _w.AdminAlerts("commande annulée"));
            Assert.Contains(p.Reference, _w.LastAdminMessage());
            Assert.Contains("1000 XAF", _w.LastAdminMessage());
            Assert.Contains("ORD-", _w.LastAdminMessage());
            Assert.False(await _w.Db().AffiliateCommissions.AnyAsync(c => c.OrderId == p.OrderId));
            Assert.Equal(0, _w.Emails());
        }

        [Fact]
        public async Task Une_commande_payee_deux_fois_alerte_l_administrateur()
        {
            var p = await _w.SeedPurchaseAsync(paymentStatus: "expired", orderStatus: "completed");
            await _w.EditAsync(p, (x, _) => Age(x, 5));
            await _w.AddPaymentAsync(p, "completed", "ref-deuxieme");
            await _w.ExpireAsync();
            await _w.ExpireAsync();
            Assert.Equal(1, _w.AdminAlerts("deux fois"));
            Assert.Equal(0, _w.Emails());
        }

        // ── (d) Client prévenu et commission posée, une seule fois ─────────

        [Theory]
        [InlineData("rapprochement")]
        [InlineData("consultation")]
        [InlineData("notification")]
        [InlineData("expiration")]
        public async Task Chaque_voie_previent_le_client_et_pose_la_commission_une_seule_fois(string path)
        {
            var p = await _w.SeedPurchaseAsync();
            await _w.ReferAsync(p);
            if (path == "consultation") await _w.StatusAsync(p.PaymentId, p.BuyerId);
            if (path == "notification") await _w.WebhookAsync("evt-1", p.Reference, "complete", 1000m);
            if (path == "expiration") { await _w.EditAsync(p, (x, _) => Age(x, 2)); await _w.ExpireAsync(); }
            await _w.ReconcileAsync();
            await _w.WebhookAsync("evt-2", p.Reference, "complete", 1000m);
            await _w.StatusAsync(p.PaymentId, p.BuyerId);

            await _w.AssertOpenedOnceAsync(p);
            Assert.Equal(1, _w.Emails());
            Assert.Equal(1, _w.ClientMessages());
            Assert.Equal(100m, (await _w.Db().AffiliateCommissions.AsNoTracking().SingleAsync(c => c.OrderId == p.OrderId)).CommissionAmount);
        }
    }

    /// <summary>Mêmes règles sur un vrai PostgreSQL : transaction, verrou et accès simultanés.</summary>
    public class PaymentReconciliationPostgresTests : IClassFixture<PostgresTestDatabase>
    {
        private readonly PaymentReconciliationWorld _w;
        private readonly PostgresTestDatabase _pg;

        public PaymentReconciliationPostgresTests(PostgresTestDatabase pg)
        {
            _pg = pg;
            _w = new PaymentReconciliationWorld(pg.CreateContext);
        }

        [PostgresFact]
        public async Task Notification_rapprochement_et_consultation_simultanes_n_ouvrent_qu_une_fois()
        {
            for (var i = 0; i < 8; i++)
            {
                var status = i % 2 == 0 ? "pending" : "completed";
                var p = await _w.SeedPurchaseAsync(status);
                var sub = await _w.SeedSubscriptionAsync(status);
                await _w.ReferAsync(p);
                await _w.EditAsync(p, (x, _) => { x.InitiatedAt = DateTime.UtcNow.AddHours(-3); x.ExpiresAt = DateTime.UtcNow.AddHours(-2); });
                _w.Email.Invocations.Clear();
                await Task.WhenAll(
                    Task.Run(_w.ReconcileAsync), Task.Run(_w.ReconcileAsync),
                    Task.Run(() => _w.WebhookAsync($"a-{p.Reference}", p.Reference, "complete", 1000m)),
                    Task.Run(() => _w.WebhookAsync($"b-{p.Reference}", p.Reference, "complete", 1000m)),
                    Task.Run(() => _w.StatusAsync(p.PaymentId, p.BuyerId)), Task.Run(_w.ExpireAsync),
                    Task.Run(() => _w.WebhookAsync($"a-{sub.Reference}", sub.Reference, "complete", 1000m)),
                    Task.Run(() => _w.WebhookAsync($"b-{sub.Reference}", sub.Reference, "complete", 1000m)));

                await _w.AssertOpenedOnceAsync(p);
                Assert.Equal(2, _w.Emails());
                await using var db = _pg.CreateContext();
                Assert.Equal(1, await db.AffiliateCommissions.CountAsync(c => c.OrderId == p.OrderId));
                Assert.Equal(1, await db.Subscriptions.CountAsync(s => s.UserId == sub.BuyerId));
                Assert.Equal(1, await db.PromoCodeUsages.CountAsync(u => u.OrderId == sub.OrderId));
            }
        }

        [PostgresFact]
        public async Task Commande_non_enregistrable_le_paiement_est_repris_au_passage_suivant()
        {
            var p = await _w.SeedPurchaseAsync();
            await using var db = _pg.CreateContext();
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"Orders\" ADD CONSTRAINT ck_panne CHECK (\"Id\" <> {p.OrderId} OR lower(\"Status\") <> 'completed')");
            try { await _w.ReconcileAsync(); }
            finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Orders\" DROP CONSTRAINT ck_panne"); }
            await _w.AssertNotOpenedAsync(p, "pending", "pending");

            await _w.ReconcileAsync();
            await _w.AssertOpenedOnceAsync(p);
        }

        [PostgresFact]
        public async Task Une_etape_secondaire_en_erreur_SQL_ne_perd_pas_la_confirmation()
        {
            var p = await _w.SeedPurchaseAsync();
            await using var db = _pg.CreateContext();
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"WalletTransactions\" RENAME TO \"WalletTransactions_panne\"");
            // La lecture du portefeuille fait partie du contrôle du montant : rien n'est confirmé tant qu'il est illisible.
            try { await _w.ReconcileAsync(); }
            finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"WalletTransactions_panne\" RENAME TO \"WalletTransactions\""); }
            await _w.AssertNotOpenedAsync(p, "pending", "pending");

            await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"WalletTopUps\" RENAME TO \"WalletTopUps_panne\"");
            try { await _w.ReconcileAsync(); }
            finally { await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"WalletTopUps_panne\" RENAME TO \"WalletTopUps\""); }
            await using var check = _pg.CreateContext();
            Assert.Equal("completed", (await check.Payments.SingleAsync(x => x.Id == p.PaymentId)).Status);
            Assert.Equal("completed", (await check.Orders.SingleAsync(x => x.Id == p.OrderId)).Status);
            Assert.Equal(1, await check.PromoCodeUsages.CountAsync(u => u.OrderId == p.OrderId));

            // Écritures manquantes : rattrapées par la réconciliation du portefeuille (idempotente).
            await new WalletService(check, NullLogger<WalletService>.Instance).SyncOrderAsync(p.OrderId);
            await _w.AssertOpenedOnceAsync(p);
        }
    }
}
