using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Séance unique payée par Mobile Money : NotchPay interrogé avant toute annulation, encaissement tardif ou
    /// après échec rendu au payeur selon la règle existante, une seule fois.
    /// </summary>
    internal sealed class BookingPaymentWorld
    {
        private static readonly IConfiguration Config = new ConfigurationBuilder().Build();
        public readonly Mock<INotchPayService> NotchPay = new();
        public readonly Mock<INtfyService> Ntfy = new();
        private readonly Func<ApplicationDbContext> _context;
        public int Tutor, Student, Profile;

        public BookingPaymentWorld(Func<ApplicationDbContext> context) => _context = context;
        public ApplicationDbContext Db() => _context();

        public async Task SeedAsync()
        {
            using var db = Db();
            User U(string n, string role) => new() { Email = $"{n}-{Guid.NewGuid():N}@t.local", Role = role, IsActive = true, FirstName = n, LastName = "T" };
            var (t, s) = (U("tuteur", "teacher"), U("eleve", "student"));
            db.Users.AddRange(t, s);
            await db.SaveChangesAsync();
            var profile = new TutorProfile { UserId = t.Id, IsActive = true, NoticeHours = 24 };
            db.TutorProfiles.Add(profile);
            await db.SaveChangesAsync();
            (Tutor, Student, Profile) = (t.Id, s.Id, profile.Id);
        }

        public TutorBookingService Service(ApplicationDbContext db)
        {
            var wallet = new WalletService(db, NullLogger<WalletService>.Instance);
            return new TutorBookingService(db, NotchPay.Object, Ntfy.Object, NullLogger<TutorBookingService>.Instance, wallet, Config,
                new TutorRefundService(db, wallet, Ntfy.Object, NullLogger<TutorRefundService>.Instance, Config));
        }

        public async Task<int> BookingAsync(double ageHours, string reference = "trx.B1", Action<TutorBooking>? edit = null)
        {
            using var db = Db();
            var b = new TutorBooking
            {
                TutorProfileId = Profile, StudentUserId = Student, PayerType = TutorPayerTypes.Student, PayerUserId = Student, BookedByUserId = Student,
                SessionDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)), StartTime = new TimeSpan(10, 0, 0), EndTime = new TimeSpan(11, 0, 0),
                PriceXaf = 9000, Status = "pending_payment", PaymentStatus = "pending", PaymentMethod = TutorPaymentMethods.MobileMoney,
                NotchpayReference = reference, PhoneNumber = "677000000", CreatedAt = DateTime.UtcNow.AddHours(-ageHours), UpdatedAt = DateTime.UtcNow.AddHours(-ageHours),
                Participants = new List<TutorBookingParticipant> { new() { StudentUserId = Student } },
            };
            edit?.Invoke(b);
            db.TutorBookings.Add(b);
            await db.SaveChangesAsync();
            return b.Id;
        }

        public async Task<int> SweepAsync(double hoursLater = 0)
        {
            using var db = Db();
            return await Service(db).CancelAbandonedPaymentsAsync(DateTime.UtcNow.AddHours(hoursLater));
        }

        public async Task WebhookAsync(string reference, string status, decimal? amount = 9000)
        {
            using var db = Db();
            Assert.True(await Service(db).TryHandleNotchPayWebhookAsync("e", "payment", new NotchPayWebhookTransaction { Reference = reference, Status = status, Amount = amount, Currency = "XAF" }));
        }

        public void ProviderSays(string reference, string status, decimal? amount = 9000) =>
            NotchPay.Setup(n => n.GetTransactionStatusAsync(reference))
                .ReturnsAsync(() => new NotchPayTransaction { Reference = reference, Status = status, Amount = amount, Currency = "XAF" });

        public void ProviderIsDown(string reference) =>
            NotchPay.Setup(n => n.GetTransactionStatusAsync(reference)).ThrowsAsync(new HttpRequestException("indisponible"));

        public async Task<string> StateAsync(int id)
        {
            using var db = Db();
            var b = await db.TutorBookings.AsNoTracking().SingleAsync(x => x.Id == id);
            return $"{b.Status}/{b.PaymentStatus}";
        }

        /// <summary>Crédits rendus au payeur pour cette séance (nombre, total).</summary>
        public async Task<(int Count, decimal Total)> RefundsAsync(int id)
        {
            using var db = Db();
            var rows = await db.WalletTransactions.AsNoTracking().Where(t => t.SourceId == id && t.EntryType == WalletEntryTypes.TutoringRefund).ToListAsync();
            return (rows.Count, rows.Sum(r => r.Amount));
        }

        public async Task<int> RevenuesAsync(int id)
        {
            using var db = Db();
            return await db.WalletTransactions.CountAsync(t => t.SourceId == id && t.EntryType == WalletEntryTypes.TutoringRevenue && t.Status != WalletEntryStatus.Reversed);
        }

        public int AdminAlerts(string title) => Ntfy.Invocations.Count(i => i.Method.Name == "PublishAdminAsync" && ((string)i.Arguments[0]).Contains(title));
    }

    public class TutorBookingPaymentVerificationTests : IAsyncLifetime
    {
        private readonly BookingPaymentWorld _w;

        public TutorBookingPaymentVerificationTests()
        {
            var (name, root) = ($"resa-{Guid.NewGuid()}", new InMemoryDatabaseRoot());
            _w = new BookingPaymentWorld(() => TestApplicationDbContext.Create(name, root));
        }

        public Task InitializeAsync() => _w.SeedAsync();
        public Task DisposeAsync() => Task.CompletedTask;

        [Fact]
        public async Task Une_seance_payee_dont_la_notification_s_est_perdue_n_est_pas_annulee()
        {
            var id = await _w.BookingAsync(3);
            _w.ProviderSays("trx.B1", "complete");
            await _w.SweepAsync();
            await _w.SweepAsync();
            Assert.Equal("pending_tutor_approval/completed", await _w.StateAsync(id));
            Assert.Equal(1, await _w.RevenuesAsync(id));
            Assert.Equal(0, (await _w.RefundsAsync(id)).Count);
        }

        [Fact]
        public async Task NotchPay_muet_n_annule_pas_la_seance_avant_une_journee()
        {
            var id = await _w.BookingAsync(3);
            _w.ProviderIsDown("trx.B1");
            Assert.Equal(0, await _w.SweepAsync());
            Assert.Equal("pending_payment/pending", await _w.StateAsync(id));
            Assert.Equal(1, await _w.SweepAsync(24));
            await _w.SweepAsync(25);
            Assert.StartsWith("cancelled/", await _w.StateAsync(id));
            Assert.Equal(1, _w.AdminAlerts("non vérifié"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Un_encaissement_apres_annulation_est_rendu_une_seule_fois_et_signale(bool webhook)
        {
            var id = await _w.BookingAsync(3);
            _w.ProviderSays("trx.B1", "pending");
            Assert.Equal(1, await _w.SweepAsync());
            _w.ProviderSays("trx.B1", "complete");
            for (var i = 0; i < 2; i++)
                if (webhook) await _w.WebhookAsync($"TBK-{id}-1", "complete"); else await _w.SweepAsync(10);
            await AssertRefundedOnceAsync(id);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Un_paiement_echoue_puis_confirme_est_rendu_une_seule_fois(bool webhook)
        {
            var id = await _w.BookingAsync(0.5);
            _w.ProviderSays("trx.B1", "failed");
            await _w.WebhookAsync($"TBK-{id}-1", "failed");
            Assert.Equal("cancelled/failed", await _w.StateAsync(id));
            _w.ProviderSays("trx.B1", "complete");
            for (var i = 0; i < 2; i++)
                if (webhook) await _w.WebhookAsync($"TBK-{id}-1", "complete"); else await _w.SweepAsync(10);
            await AssertRefundedOnceAsync(id);
        }

        [Fact]
        public async Task Un_ecart_de_montant_n_ouvre_rien_et_alerte_une_seule_fois()
        {
            var id = await _w.BookingAsync(3);
            _w.ProviderSays("trx.B1", "complete", 100);
            await _w.WebhookAsync($"TBK-{id}-1", "complete", 100);
            await _w.WebhookAsync($"TBK-{id}-1", "complete", 100);
            await _w.SweepAsync();
            await _w.SweepAsync(5);
            Assert.StartsWith("cancelled/", await _w.StateAsync(id));
            Assert.Equal(0, await _w.RevenuesAsync(id));
            Assert.Equal(0, (await _w.RefundsAsync(id)).Count);
            Assert.Equal(1, _w.AdminAlerts("Écart de montant"));
        }

        [Fact]
        public async Task Une_seance_annulee_pendant_la_confirmation_du_paiement_est_reprise()
        {
            var id = await _w.BookingAsync(1, edit: b => { b.Status = "cancelled"; b.PaymentStatus = "completed"; b.PaymentFeeXaf = 180; });
            await _w.SweepAsync();
            await _w.SweepAsync();
            await AssertRefundedOnceAsync(id);
        }

        [Fact]
        public async Task Un_paiement_confirme_quand_le_delai_de_reponse_du_tuteur_est_passe_est_rendu()
        {
            var id = await _w.BookingAsync(25);
            _w.ProviderSays("trx.B1", "complete");
            await _w.SweepAsync();
            await _w.SweepAsync();
            await AssertRefundedOnceAsync(id);
        }

        private async Task AssertRefundedOnceAsync(int id)
        {
            Assert.Equal("cancelled/refunded", await _w.StateAsync(id));
            var refunds = await _w.RefundsAsync(id);
            Assert.Equal(1, refunds.Count);
            Assert.InRange(refunds.Total, 1, 8999);
            Assert.Equal(0, await _w.RevenuesAsync(id));
            Assert.Equal(1, _w.AdminAlerts("séance annulée"));
        }
    }

    public class TutorBookingPaymentVerificationPostgresTests : IClassFixture<PostgresTestDatabase>
    {
        private readonly PostgresTestDatabase _pg;
        public TutorBookingPaymentVerificationPostgresTests(PostgresTestDatabase pg) => _pg = pg;

        [PostgresFact]
        public Task Notifications_et_passages_simultanes_ne_confirment_qu_une_fois() => RunAsync(3, "pending_tutor_approval/completed", 0, 1);

        [PostgresFact]
        public Task Notifications_et_passages_simultanes_ne_remboursent_qu_une_fois() => RunAsync(25, "cancelled/refunded", 1, 0);

        private async Task RunAsync(double age, string state, int refunds, int revenues)
        {
            var w = new BookingPaymentWorld(_pg.CreateContext);
            await w.SeedAsync();
            var reference = $"trx.{Guid.NewGuid():N}";
            var id = await w.BookingAsync(age, reference);
            w.ProviderSays(reference, "complete");
            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => i % 2 == 0 ? w.WebhookAsync($"TBK-{id}-1", "complete") : (Task)w.SweepAsync()));
            Assert.Equal(state, await w.StateAsync(id));
            Assert.Equal(refunds, (await w.RefundsAsync(id)).Count);
            Assert.Equal(revenues, await w.RevenuesAsync(id));
            Assert.Equal(refunds, w.AdminAlerts("séance annulée"));
        }
    }
}
