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
    /// Engagement mensuel payé en une fois par Mobile Money : NotchPay interrogé avant d'annuler, encaissement tardif
    /// ou après échec rendu séance par séance selon la règle existante, une seule fois.
    /// </summary>
    public class TutorEngagementPaymentVerificationTests
    {
        private static readonly IConfiguration Config = new ConfigurationBuilder().Build();
        private readonly InMemoryDatabaseRoot _root = new();
        private readonly string _name = $"mensuel-{Guid.NewGuid()}";
        private readonly Mock<INotchPayService> _notchPay = new();
        private readonly Mock<INtfyService> _ntfy = new();
        private int _tutor, _student;

        private readonly Func<ApplicationDbContext> _db;

        public TutorEngagementPaymentVerificationTests() => _db = () => TestApplicationDbContext.Create(_name, _root);
        internal TutorEngagementPaymentVerificationTests(Func<ApplicationDbContext> db) => _db = db;

        private ApplicationDbContext Db() => _db();

        /// <summary>Notifications et passages simultanés sur un même engagement.</summary>
        internal async Task RunConcurrentlyAsync(double ageHours, bool refunded)
        {
            var id = await SeedAsync(ageHours);
            ProviderSays("complete");
            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => i % 2 == 0 ? WebhookAsync(id, "complete") : (Task)SweepAsync()));
            if (refunded) { await AssertRefundedOnceAsync(id); return; }
            Assert.Equal("pending_tutor_approval/completed/pending_tutor_approval:completed", await StateAsync(id));
            Assert.Equal(2, await EntriesAsync(WalletEntryTypes.TutoringRevenue));
        }

        private TutorEngagementService Service(ApplicationDbContext db)
        {
            var wallet = new WalletService(db, NullLogger<WalletService>.Instance);
            return new TutorEngagementService(db, _notchPay.Object, _ntfy.Object, NullLogger<TutorEngagementService>.Instance, wallet, Config,
                new TutorRefundService(db, wallet, _ntfy.Object, NullLogger<TutorRefundService>.Instance, Config));
        }

        /// <summary>Deux séances de 9 000 XAF, 18 000 XAF payés en une fois.</summary>
        private async Task<int> SeedAsync(double ageHours, Action<TutorEngagement>? edit = null)
        {
            using var db = Db();
            var tutor = new User { Email = "t@t.local", Role = "teacher", IsActive = true, FirstName = "T", LastName = "T" };
            var student = new User { Email = "e@t.local", Role = "student", IsActive = true, FirstName = "E", LastName = "E" };
            db.Users.AddRange(tutor, student);
            await db.SaveChangesAsync();
            (_tutor, _student) = (tutor.Id, student.Id);
            var profile = new TutorProfile { UserId = tutor.Id, IsActive = true, NoticeHours = 24 };
            db.TutorProfiles.Add(profile);
            await db.SaveChangesAsync();
            var created = DateTime.UtcNow.AddHours(-ageHours);
            var start = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7));
            var e = new TutorEngagement
            {
                TutorProfileId = profile.Id, StudentUserId = student.Id, PayerType = TutorPayerTypes.Student, PayerUserId = student.Id, BookedByUserId = student.Id,
                StartDate = start, EndDate = start.AddDays(27), TotalXaf = 18000, Status = TutorEngagementStatuses.PendingPayment, PaymentStatus = "pending",
                PaymentMethod = TutorPaymentMethods.MobileMoney, NotchpayReference = "trx.E1", CreatedAt = created, UpdatedAt = created,
                ResponseDeadlineAt = created.AddHours(24), Mode = "online",
                Sessions = Enumerable.Range(0, 2).Select(i => new TutorBooking
                {
                    TutorProfileId = profile.Id, StudentUserId = student.Id, PayerType = TutorPayerTypes.Student, PayerUserId = student.Id, BookedByUserId = student.Id,
                    SessionDate = start.AddDays(7 * i), StartTime = new TimeSpan(10, 0, 0), EndTime = new TimeSpan(11, 0, 0), PriceXaf = 9000,
                    Status = "pending_payment", PaymentStatus = "pending", PaymentMethod = TutorPaymentMethods.MobileMoney, CreatedAt = created, UpdatedAt = created,
                    Participants = new List<TutorBookingParticipant> { new() { StudentUserId = student.Id } },
                }).ToList(),
            };
            edit?.Invoke(e);
            db.TutorEngagements.Add(e);
            await db.SaveChangesAsync();
            return e.Id;
        }

        private async Task<int> SweepAsync(double hoursLater = 0)
        {
            using var db = Db();
            return await Service(db).CancelAbandonedPaymentsAsync(DateTime.UtcNow.AddHours(hoursLater));
        }

        private async Task WebhookAsync(int id, string status, decimal amount = 18000)
        {
            using var db = Db();
            Assert.True(await Service(db).TryHandleNotchPayWebhookAsync("e", "payment", new NotchPayWebhookTransaction { Reference = $"TEN-{id}-1", Status = status, Amount = amount, Currency = "XAF" }));
        }

        private void ProviderSays(string status, decimal? amount = 18000) =>
            _notchPay.Setup(n => n.GetTransactionStatusAsync("trx.E1")).ReturnsAsync(() => new NotchPayTransaction { Reference = "trx.E1", Status = status, Amount = amount, Currency = "XAF" });

        private async Task<string> StateAsync(int id)
        {
            using var db = Db();
            var e = await db.TutorEngagements.AsNoTracking().Include(x => x.Sessions).SingleAsync(x => x.Id == id);
            return $"{e.Status}/{e.PaymentStatus}/{string.Join(",", e.Sessions.Select(s => $"{s.Status}:{s.PaymentStatus}").Distinct())}";
        }

        private async Task<int> EntriesAsync(string type)
        {
            using var db = Db();
            return await db.WalletTransactions.CountAsync(t => t.EntryType == type && t.Status != WalletEntryStatus.Reversed);
        }

        private int AdminAlerts(string title) => _ntfy.Invocations.Count(i => i.Method.Name == "PublishAdminAsync" && ((string)i.Arguments[0]).Contains(title));

        private async Task AssertRefundedOnceAsync(int id)
        {
            Assert.Equal("cancelled/completed/cancelled:refunded", await StateAsync(id));
            Assert.Equal(2, await EntriesAsync(WalletEntryTypes.TutoringRefund));
            Assert.Equal(0, await EntriesAsync(WalletEntryTypes.TutoringRevenue));
            using var db = Db();
            Assert.InRange(await new WalletService(db, NullLogger<WalletService>.Instance).GetAvailableAsync(_student), 1, 17999);
            Assert.Equal(1, AdminAlerts("engagement annulé"));
        }

        [Fact]
        public async Task Un_engagement_paye_dont_la_notification_s_est_perdue_n_est_pas_annule()
        {
            var id = await SeedAsync(3);
            ProviderSays("complete");
            await SweepAsync();
            await SweepAsync();
            Assert.Equal("pending_tutor_approval/completed/pending_tutor_approval:completed", await StateAsync(id));
            Assert.Equal(2, await EntriesAsync(WalletEntryTypes.TutoringRevenue));
            Assert.Equal(0, await EntriesAsync(WalletEntryTypes.TutoringRefund));
        }

        [Fact]
        public async Task NotchPay_muet_n_annule_pas_l_engagement_avant_une_journee()
        {
            var id = await SeedAsync(3);
            _notchPay.Setup(n => n.GetTransactionStatusAsync("trx.E1")).ThrowsAsync(new HttpRequestException("indisponible"));
            Assert.Equal(0, await SweepAsync());
            Assert.StartsWith("pending_payment/pending", await StateAsync(id));
            Assert.Equal(1, await SweepAsync(24));
            await SweepAsync(25);
            Assert.StartsWith("cancelled/", await StateAsync(id));
            Assert.Equal(1, AdminAlerts("non vérifié"));
        }

        [Theory]
        [InlineData("pending", true)]
        [InlineData("pending", false)]
        [InlineData("failed", true)]
        [InlineData("failed", false)]
        public async Task Un_encaissement_apres_abandon_ou_echec_est_rendu_une_seule_fois(string first, bool webhook)
        {
            var id = await SeedAsync(3);
            ProviderSays(first);
            if (first == "failed") await WebhookAsync(id, "failed"); else await SweepAsync();
            Assert.StartsWith($"cancelled/{first}", await StateAsync(id));
            ProviderSays("complete");
            for (var i = 0; i < 2; i++)
                if (webhook) await WebhookAsync(id, "complete"); else await SweepAsync(10);
            await AssertRefundedOnceAsync(id);
        }

        [Fact]
        public async Task Un_ecart_de_montant_n_ouvre_rien_et_alerte_une_seule_fois()
        {
            var id = await SeedAsync(3);
            ProviderSays("complete", 9000);
            await WebhookAsync(id, "complete", 9000);
            await WebhookAsync(id, "complete", 9000);
            await SweepAsync();
            await SweepAsync(5);
            Assert.StartsWith("cancelled/", await StateAsync(id));
            Assert.Equal(0, await EntriesAsync(WalletEntryTypes.TutoringRevenue) + await EntriesAsync(WalletEntryTypes.TutoringRefund));
            Assert.Equal(1, AdminAlerts("Écart de montant"));
        }

        [Fact]
        public async Task Un_engagement_annule_pendant_la_confirmation_du_paiement_est_repris()
        {
            var id = await SeedAsync(1, e =>
            {
                (e.Status, e.PaymentStatus, e.PaymentFeeXaf) = (TutorEngagementStatuses.Cancelled, "completed", 360);
                foreach (var s in e.Sessions) (s.Status, s.PaymentStatus, s.PaymentFeeXaf) = ("cancelled", "completed", 180);
            });
            await SweepAsync();
            await SweepAsync();
            await AssertRefundedOnceAsync(id);
        }

        [Fact]
        public async Task Un_paiement_confirme_quand_le_delai_de_reponse_du_tuteur_est_passe_est_rendu()
        {
            var id = await SeedAsync(25);
            ProviderSays("complete");
            await SweepAsync();
            await SweepAsync();
            await AssertRefundedOnceAsync(id);
        }
    }

    public class TutorEngagementPaymentConfirmedPostgresTests : IClassFixture<PostgresTestDatabase>
    {
        private readonly PostgresTestDatabase _pg;
        public TutorEngagementPaymentConfirmedPostgresTests(PostgresTestDatabase pg) => _pg = pg;

        [PostgresFact]
        public async Task Une_confirmation_simultanee_n_est_appliquee_qu_une_fois()
        {
            await CompleteSchemaAsync(_pg);
            await new TutorEngagementPaymentVerificationTests(_pg.CreateContext).RunConcurrentlyAsync(3, refunded: false);
        }

        /// <summary>Colonnes ajoutées depuis par d'autres scripts, que la base de test ne rejoue pas.</summary>
        internal static async Task CompleteSchemaAsync(PostgresTestDatabase pg)
        {
            await using var db = pg.CreateContext();
            await db.Database.ExecuteSqlRawAsync(@"
                ALTER TABLE ""TutorEngagements"" ADD COLUMN IF NOT EXISTS ""LocationAddress"" varchar(300), ADD COLUMN IF NOT EXISTS ""LocationNote"" varchar(500);
                ALTER TABLE ""TutorEngagements"" ADD COLUMN IF NOT EXISTS ""PublicId"" uuid NOT NULL DEFAULT gen_random_uuid();");
        }
    }

    public class TutorEngagementLateRefundPostgresTests : IClassFixture<PostgresTestDatabase>
    {
        private readonly PostgresTestDatabase _pg;
        public TutorEngagementLateRefundPostgresTests(PostgresTestDatabase pg) => _pg = pg;

        [PostgresFact]
        public async Task Un_remboursement_tardif_simultane_n_est_fait_qu_une_fois()
        {
            await TutorEngagementPaymentConfirmedPostgresTests.CompleteSchemaAsync(_pg);
            await new TutorEngagementPaymentVerificationTests(_pg.CreateContext).RunConcurrentlyAsync(25, refunded: true);
        }
    }
}
