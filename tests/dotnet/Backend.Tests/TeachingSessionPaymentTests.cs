using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Paiement d'une place en séance payante : inscription enregistrée avant l'appel à NotchPay, montant comparé,
    /// rapprochement, confirmation tardive et réinscription.
    /// </summary>
    internal sealed class SessionPaymentWorld
    {
        public readonly Mock<INotchPayService> NotchPay = new();
        public readonly Mock<INtfyService> Ntfy = new();
        private readonly Func<ApplicationDbContext> _context;
        private int _seq;
        public int Teacher, Awa, Ben;

        public SessionPaymentWorld(Func<ApplicationDbContext> context)
        {
            _context = context;
            NotchPay.Setup(n => n.InitiatePaymentAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<int>(), It.IsAny<string>(),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "SESS"))
                .ReturnsAsync(() => new NotchPayInitiateResponse { Transaction = new NotchPayTransaction { Reference = $"trx.S{++_seq}" } });
        }

        public ApplicationDbContext Db() => _context();

        public async Task SeedAsync()
        {
            using var db = Db();
            User U(string n, string role) => new() { Email = $"{n}-{Guid.NewGuid():N}@t.local", Role = role, IsActive = true, FirstName = n, LastName = "T" };
            var (t, a, b) = (U("prof", "teacher"), U("awa", "student"), U("ben", "student"));
            db.Users.AddRange(t, a, b);
            await db.SaveChangesAsync();
            (Teacher, Awa, Ben) = (t.Id, a.Id, b.Id);
        }

        public TeachingSessionService Service(ApplicationDbContext db) => new(db, NotchPay.Object, Ntfy.Object, new Mock<IEmailService>().Object,
            new WalletService(db, NullLogger<WalletService>.Instance), NullLogger<TeachingSessionService>.Instance);

        public async Task<int> SessionAsync(int? places = null)
        {
            using var db = Db();
            var s = await Service(db).CreateAsync(Teacher, new CreateSessionRequestDto
                { Title = "Révision", Type = "live", StartDate = DateTime.UtcNow.AddDays(3), DurationMinutes = 60, IsFree = false, PriceXaf = 3000, MaxParticipants = places });
            return s.Id;
        }

        public async Task EnrollAsync(int student, int session)
        {
            using var db = Db();
            await Service(db).EnrollAsync(student, session, new EnrollSessionRequestDto { Phone = "677123456" });
        }

        public async Task CancelAsync(int session)
        {
            using var db = Db();
            await Service(db).CancelAsync(Teacher, session, new CancelSessionRequestDto());
        }

        public async Task WebhookAsync(string reference, string status, decimal? amount = 3000m)
        {
            using var db = Db();
            Assert.True(await Service(db).TryHandleNotchPayWebhookAsync("e", "payment", new NotchPayWebhookTransaction { Reference = reference, Status = status, Amount = amount, Currency = "XAF" }));
        }

        public void ProviderSays(string reference, string status, decimal? amount = 3000m) =>
            NotchPay.Setup(n => n.GetTransactionStatusAsync(reference))
                .ReturnsAsync(() => new NotchPayTransaction { Reference = reference, Status = status, Amount = amount, Currency = "XAF" });

        public void ProviderIsDown(string reference) =>
            NotchPay.Setup(n => n.GetTransactionStatusAsync(reference)).ThrowsAsync(new HttpRequestException("indisponible"));

        public SessionEnrollment? Row(int student, int session)
        {
            using var db = Db();
            return db.SessionEnrollments.AsNoTracking().FirstOrDefault(e => e.StudentId == student && e.SessionId == session);
        }

        public async Task<int> SalesAsync()
        {
            using var db = Db();
            return await db.WalletTransactions.CountAsync(t => t.OwnerId == Teacher && t.EntryType == WalletEntryTypes.TutoringRevenue);
        }

        public int AdminAlerts(string title) => Ntfy.Invocations.Count(i => i.Method.Name == "PublishAdminAsync" && ((string)i.Arguments[0]).Contains(title));
        public int Initiated() => NotchPay.Invocations.Count(i => i.Method.Name == "InitiatePaymentAsync");
    }

    public class TeachingSessionPaymentTests : IAsyncLifetime
    {
        private readonly SessionPaymentWorld _w;

        public TeachingSessionPaymentTests()
        {
            var (name, root) = ($"seances-{Guid.NewGuid()}", new InMemoryDatabaseRoot());
            _w = new SessionPaymentWorld(() => TestApplicationDbContext.Create(name, root));
        }

        public Task InitializeAsync() => _w.SeedAsync();
        public Task DisposeAsync() => Task.CompletedTask;

        [Fact]
        public async Task L_inscription_est_enregistree_avant_l_appel_a_NotchPay()
        {
            var s = await _w.SessionAsync();
            string? during = null;
            _w.NotchPay.Setup(n => n.InitiatePaymentAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<int>(), It.IsAny<string>(),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "SESS"))
                .ReturnsAsync((string _, decimal _, int id, string _, string _, string _, string _, string _) =>
                {
                    var row = _w.Row(_w.Awa, s);
                    during = $"{row?.PaymentStatus}/{row?.Id == id}";
                    return new NotchPayInitiateResponse { Transaction = new NotchPayTransaction { Reference = "trx.A" } };
                });
            await _w.EnrollAsync(_w.Awa, s);
            Assert.Equal("pending/True", during);
            Assert.Equal("trx.A", _w.Row(_w.Awa, s)!.NotchpayReference);
        }

        [Theory]
        [InlineData(500)]
        [InlineData(30000)]
        public async Task Un_montant_different_ne_confirme_pas_la_place_et_alerte_une_seule_fois(int amount)
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "complete", amount);
            await _w.WebhookAsync("SESS-1-1", "complete", amount);
            await _w.WebhookAsync("SESS-1-1", "complete", amount);
            Assert.Equal("pending", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(0, await _w.SalesAsync());
            Assert.Equal(1, _w.AdminAlerts("Écart de montant"));
        }

        [Fact]
        public async Task La_notification_au_format_marchand_retrouve_l_inscription()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "complete");
            var reference = $"SESS-{_w.Row(_w.Awa, s)!.Id}-1792513730";
            await _w.WebhookAsync(reference, "complete");
            await _w.WebhookAsync(reference, "complete");
            Assert.Equal("paid", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, await _w.SalesAsync());
        }

        [Fact]
        public async Task Un_paiement_echoue_permet_de_se_reinscrire()
        {
            var s = await _w.SessionAsync(places: 1);
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "failed");
            await _w.WebhookAsync($"SESS-{_w.Row(_w.Awa, s)!.Id}-1", "failed");
            await _w.EnrollAsync(_w.Awa, s);
            var row = _w.Row(_w.Awa, s)!;
            Assert.Equal(("pending", "trx.S2"), (row.PaymentStatus, row.NotchpayReference));
            Assert.Equal(2, _w.Initiated());
        }

        [Fact]
        public async Task Une_place_echouee_est_rendue_aux_autres()
        {
            var s = await _w.SessionAsync(places: 1);
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "failed");
            await _w.WebhookAsync($"SESS-{_w.Row(_w.Awa, s)!.Id}-1", "failed");
            using (var db = _w.Db()) Assert.Equal(0, (await _w.Service(db).GetByIdAsync(s))!.EnrolledCount);
            await _w.EnrollAsync(_w.Ben, s);
            Assert.Equal("pending", _w.Row(_w.Ben, s)!.PaymentStatus);
        }

        [Fact]
        public async Task Une_seance_annulee_puis_payee_suit_la_regle_de_remboursement_de_la_seance()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            await _w.CancelAsync(s);
            _w.ProviderSays("trx.S1", "complete");
            var reference = $"SESS-{_w.Row(_w.Awa, s)!.Id}-1";
            await _w.WebhookAsync(reference, "complete");
            await _w.WebhookAsync(reference, "complete");
            Assert.Equal("refunded", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(0, await _w.SalesAsync());
            Assert.Equal(1, _w.AdminAlerts("Remboursement manuel requis"));
        }

        [Fact]
        public async Task Une_reinscription_dont_l_ancien_paiement_est_en_fait_encaisse_ne_fait_pas_payer_deux_fois()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "complete");
            await _w.EnrollAsync(_w.Awa, s);
            Assert.Equal("paid", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, _w.Initiated());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Une_reinscription_attend_quand_le_premier_paiement_n_est_pas_tranche(bool down)
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            if (down) _w.ProviderIsDown("trx.S1"); else _w.ProviderSays("trx.S1", "pending");
            await Assert.ThrowsAsync<InvalidOperationException>(() => _w.EnrollAsync(_w.Awa, s));
            Assert.Equal(1, _w.Initiated());
        }

        // ── Rapprochement ──

        [Fact]
        public async Task Une_notification_perdue_est_rattrapee_une_seule_fois()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "complete");
            Assert.Equal(1, await ReconcileAsync(0.5));
            Assert.Equal(0, await ReconcileAsync(1));
            Assert.Equal("paid", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, await _w.SalesAsync());
        }

        [Fact]
        public async Task NotchPay_muet_garde_la_place_puis_la_libere_avec_une_alerte()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderIsDown("trx.S1");
            Assert.Equal(0, await ReconcileAsync(20));
            Assert.Equal("pending", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, await ReconcileAsync(27));
            Assert.Equal(0, await ReconcileAsync(28));
            Assert.Equal("failed", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, _w.AdminAlerts("non vérifié"));
        }

        [Fact]
        public async Task Un_encaissement_tardif_ouvre_la_place_encore_libre()
        {
            var s = await _w.SessionAsync(places: 1);
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "pending");
            Assert.Equal(0, await ReconcileAsync(1));
            Assert.Equal(1, await ReconcileAsync(3));
            Assert.Equal("failed", _w.Row(_w.Awa, s)!.PaymentStatus);
            _w.ProviderSays("trx.S1", "complete");
            Assert.Equal(1, await ReconcileAsync(5));
            Assert.Equal("paid", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, await _w.SalesAsync());
        }

        [Fact]
        public async Task Un_encaissement_tardif_sur_une_place_reprise_demande_un_remboursement()
        {
            var s = await _w.SessionAsync(places: 1);
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "failed");
            await ReconcileAsync(1);
            await _w.EnrollAsync(_w.Ben, s);
            _w.ProviderSays("trx.S1", "complete");
            _w.ProviderSays("trx.S2", "complete");
            await ReconcileAsync(3);
            await ReconcileAsync(4);
            Assert.Equal("refunded", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal("paid", _w.Row(_w.Ben, s)!.PaymentStatus);
            Assert.Equal(1, await _w.SalesAsync());
            Assert.Equal(1, _w.AdminAlerts("Remboursement manuel requis"));
        }

        [Fact]
        public async Task Un_ecart_de_montant_au_rapprochement_n_ouvre_rien_et_alerte_une_seule_fois()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            _w.ProviderSays("trx.S1", "complete", 100m);
            await ReconcileAsync(1);
            await ReconcileAsync(3);
            await ReconcileAsync(4);
            Assert.Equal("failed", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(0, await _w.SalesAsync());
            Assert.Equal(1, _w.AdminAlerts("Écart de montant"));
        }

        [Fact]
        public async Task Une_seance_annulee_pendant_la_confirmation_est_reprise()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            using (var db = _w.Db())
            {
                (await db.SessionEnrollments.SingleAsync()).PaymentStatus = "paid";
                var session = await db.Sessions.SingleAsync();
                (session.Status, session.CancelledAt) = ("cancelled", DateTime.UtcNow);
                await db.SaveChangesAsync();
            }
            Assert.Equal(1, await ReconcileAsync(1));
            Assert.Equal(0, await ReconcileAsync(2));
            Assert.Equal("refunded", _w.Row(_w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, _w.AdminAlerts("Remboursement manuel requis"));
        }

        [Fact]
        public async Task Une_place_confirmee_pendant_le_passage_n_est_pas_prise_pour_une_seance_annulee()
        {
            var s = await _w.SessionAsync();
            await _w.EnrollAsync(_w.Awa, s);
            await _w.EnrollAsync(_w.Ben, s);
            _w.ProviderSays("trx.S2", "complete");
            // La notification de Ben arrive pendant que le passage interroge NotchPay pour Awa.
            _w.NotchPay.Setup(n => n.GetTransactionStatusAsync("trx.S1")).Returns(async () =>
            {
                await _w.WebhookAsync($"SESS-{_w.Row(_w.Ben, s)!.Id}-1", "complete");
                return new NotchPayTransaction { Reference = "trx.S1", Status = "pending" };
            });
            await ReconcileAsync(1);
            Assert.Equal("paid", _w.Row(_w.Ben, s)!.PaymentStatus);
            Assert.Equal(0, _w.AdminAlerts("Remboursement manuel requis"));
        }

        [Fact]
        public async Task Une_panne_a_l_initiation_garde_une_trace_et_permet_de_recommencer()
        {
            var s = await _w.SessionAsync();
            var down = true;
            _w.NotchPay.Setup(n => n.InitiatePaymentAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<int>(), It.IsAny<string>(),
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "SESS"))
                .Returns(() => down ? throw new HttpRequestException("panne") : Task.FromResult(new NotchPayInitiateResponse { Transaction = new NotchPayTransaction { Reference = "trx.OK" } }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _w.EnrollAsync(_w.Awa, s));
            Assert.Equal("failed", _w.Row(_w.Awa, s)!.PaymentStatus);
            down = false;
            await _w.EnrollAsync(_w.Awa, s);
            Assert.Equal(("pending", "trx.OK"), (_w.Row(_w.Awa, s)!.PaymentStatus, _w.Row(_w.Awa, s)!.NotchpayReference));
        }

        [Fact]
        public async Task Un_encaissement_sous_une_reference_inconnue_alerte_une_seule_fois()
        {
            await _w.WebhookAsync("SESS-999-1", "complete");
            await _w.WebhookAsync("SESS-999-1", "complete");
            await _w.WebhookAsync("SESS-998-1", "failed");
            Assert.Equal(1, _w.AdminAlerts("sans objet correspondant"));
        }

        private async Task<int> ReconcileAsync(double hoursLater)
        {
            using var db = _w.Db();
            return await _w.Service(db).ReconcilePaymentsAsync(DateTime.UtcNow.AddHours(hoursLater));
        }
    }

    public class TeachingSessionPaymentPostgresTests : IClassFixture<PostgresTestDatabase>
    {
        private readonly PostgresTestDatabase _pg;
        public TeachingSessionPaymentPostgresTests(PostgresTestDatabase pg) => _pg = pg;

        [PostgresFact]
        public async Task Notifications_et_rapprochements_simultanes_ne_confirment_qu_une_fois()
        {
            var w = new SessionPaymentWorld(_pg.CreateContext);
            await w.SeedAsync();
            var s = await w.SessionAsync();
            await w.EnrollAsync(w.Awa, s);
            w.ProviderSays("trx.S1", "complete");
            var reference = $"SESS-{w.Row(w.Awa, s)!.Id}-1";
            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => i % 2 == 0 ? w.WebhookAsync(reference, "complete") : Reconcile(w)));
            Assert.Equal("paid", w.Row(w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, await w.SalesAsync());
            Assert.Equal(2, w.Ntfy.Invocations.Count(i => i.Method.Name == "PublishAsync"));
        }

        [PostgresFact]
        public async Task Deux_reinscriptions_simultanees_ne_lancent_qu_un_paiement()
        {
            var w = new SessionPaymentWorld(_pg.CreateContext);
            await w.SeedAsync();
            var s = await w.SessionAsync();
            await w.EnrollAsync(w.Awa, s);
            w.ProviderSays("trx.S1", "failed");
            await Reconcile(w);
            var tries = await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ =>
            {
                try { await w.EnrollAsync(w.Awa, s); return true; }
                catch (InvalidOperationException) { return false; }
            }));
            Assert.Equal(1, tries.Count(x => x));
            Assert.Equal(2, w.Initiated());
        }

        [PostgresFact]
        public async Task Une_meme_alerte_simultanee_ne_part_qu_une_fois()
        {
            var w = new SessionPaymentWorld(_pg.CreateContext);
            await w.SeedAsync();
            var s = await w.SessionAsync();
            await w.EnrollAsync(w.Awa, s);
            w.ProviderSays("trx.S1", "complete", 1m);
            await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Reconcile(w)));
            Assert.Equal("pending", w.Row(w.Awa, s)!.PaymentStatus);
            Assert.Equal(1, w.AdminAlerts("Écart de montant"));
        }

        private static async Task Reconcile(SessionPaymentWorld w)
        {
            using var db = w.Db();
            await w.Service(db).ReconcilePaymentsAsync(DateTime.UtcNow.AddHours(1));
        }
    }
}
