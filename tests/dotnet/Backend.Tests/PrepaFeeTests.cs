using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Backend.Controllers;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Prépa, lot 3 étape 12 : frais de session. Échéancier en tranches, paiement en ligne (candidat ou parent relié)
/// crédité au portefeuille de l'établissement sans commission, paiements notés hors ligne, remboursement et retrait
/// plafonnés par les frais encaissés en ligne (règle 17.14 assouplie), rappels d'échéance.
/// Vrais WalletService et WithdrawalService sur le modèle EF (InMemory) ; NotchPay et ntfy simulés.
/// </summary>
public class PrepaFeeTests
{
    // ── Calcul ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Imputation_dans_l_ordre_des_dates_retard_et_prochaine_tranche()
    {
        var t = new[]
        {
            new PrepaFeeMath.Tranche(2, "Deuxième", 50_000, new DateTime(2027, 2, 1)),
            new PrepaFeeMath.Tranche(1, "Inscription", 30_000, new DateTime(2026, 11, 1)),
            new PrepaFeeMath.Tranche(3, "Solde", 20_000, new DateTime(2027, 4, 1)),
        };
        var st = PrepaFeeMath.Compute(t, 45_000, new DateTime(2027, 3, 1));
        Assert.Equal((100_000m, 45_000m, 55_000m), (st.TotalXaf, st.PaidXaf, st.RemainingXaf));
        Assert.Equal(new[] { 1, 2, 3 }, st.Tranches.Select(x => x.Id));
        Assert.True(st.Tranches[0].Paid);
        Assert.Equal(15_000m, st.Tranches[1].CoveredXaf);
        Assert.True(st.Tranches[1].Late);
        Assert.False(st.Tranches[2].Late);
        Assert.Equal(35_000m, st.OverdueXaf);
        Assert.Equal(2, st.Next!.Id);

        var tout = PrepaFeeMath.Compute(t, 100_000, new DateTime(2027, 5, 1));
        Assert.Null(tout.Next);
        Assert.Equal(0m, tout.OverdueXaf);
        Assert.Equal(0m, tout.RemainingXaf);
    }

    // ── Mise en place ─────────────────────────────────────────────────────────────────────────────────────

    private static ClaimsPrincipal Principal(int id, string role) => new(new ClaimsIdentity(new[]
    {
        new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim("sub", id.ToString()),
        new Claim("userId", id.ToString()), new Claim(ClaimTypes.Role, role), new Claim("role", role),
    }, "test"));

    private static JsonElement Body(IActionResult r) =>
        JsonSerializer.SerializeToElement(((ObjectResult)r).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static int Status(IActionResult r) => r is ObjectResult o ? o.StatusCode ?? 200 : r is StatusCodeResult s ? s.StatusCode : 200;

    private sealed class World
    {
        public TestApplicationDbContext Db = TestApplicationDbContext.Create();
        public Institution Inst = null!;
        public User Account = null!, Other = null!, Parent = null!, Stranger = null!;
        public List<User> Candidates = new();
        public StudyGroup Session = null!;
        public ServiceProvider Services = null!;
        public Mock<INotchPayService> NotchPay = new();
        public Mock<INtfyService> Ntfy = new();
        public WalletService Wallet = null!;
        public PrepaFeeService Fees = null!;
        public WithdrawalService Withdrawals = null!;
        public int Seq;
    }

    private static World Build()
    {
        var w = new World();
        w.Inst = new Institution { Name = "Prépa Excellence", Country = "CM", City = "Yaoundé", Type = "centre_concours" };
        var autre = new Institution { Name = "Autre prépa", Country = "CM", City = "Douala", Type = "centre_concours" };
        w.Db.Institutions.AddRange(w.Inst, autre);
        w.Db.SaveChanges();
        w.Account = new User { Email = "prepa-f@it.local", Role = "institution", IsActive = true, InstitutionId = w.Inst.Id };
        w.Other = new User { Email = "autre-f@it.local", Role = "institution", IsActive = true, InstitutionId = autre.Id };
        w.Parent = new User { Email = "maman-f@it.local", Role = "parent", IsActive = true, FirstName = "Maman" };
        w.Stranger = new User { Email = "inconnu-f@it.local", Role = "parent", IsActive = true };
        w.Db.Users.AddRange(w.Account, w.Other, w.Parent, w.Stranger);
        for (var i = 0; i < 3; i++)
            w.Candidates.Add(new User { Email = $"cf{i}@it.local", Role = "student", IsActive = true, FirstName = $"C{i}", LastName = "Test" });
        w.Db.Users.AddRange(w.Candidates);
        w.Db.SaveChanges();
        w.Session = new StudyGroup { OwnerId = w.Account.Id, Name = "Prépa ENSP 2027", JoinCode = "ENSP2027", ExamType = "ENSP" };
        w.Db.StudyGroups.Add(w.Session);
        w.Db.SaveChanges();
        foreach (var c in w.Candidates)
            w.Db.StudyGroupMembers.Add(new StudyGroupMember { StudyGroupId = w.Session.Id, UserId = c.Id });
        w.Db.ParentStudentLinks.Add(new ParentStudentLink { ParentId = w.Parent.Id, StudentId = w.Candidates[0].Id, Status = "accepted", InitiatedBy = w.Parent.Id });
        w.Db.SaveChanges();

        w.NotchPay.Setup(n => n.InitiatePaymentAsync(It.IsAny<string>(), It.IsAny<decimal>(), It.IsAny<int>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "PFEE"))
            .ReturnsAsync((string _, decimal _, int id, string _, string _, string _, string _, string _) =>
                new NotchPayInitiateResponse { Transaction = new NotchPayTransaction { Reference = $"PFEE-{id}-{++w.Seq}" } });
        w.NotchPay.Setup(n => n.CreateTransferAsync(It.IsAny<NotchPayTransferRequest>()))
            .ReturnsAsync((NotchPayTransferRequest r) => new NotchPayTransfer { Id = $"trf_{r.Reference}", Reference = r.Reference, Status = "pending" });

        w.Wallet = new WalletService(w.Db, NullLogger<WalletService>.Instance);
        var withdrawals = w.Withdrawals = new WithdrawalService(w.Db, w.Wallet, w.NotchPay.Object, w.Ntfy.Object, NullLogger<WithdrawalService>.Instance);
        w.Fees = new PrepaFeeService(w.Db, w.NotchPay.Object, w.Wallet, withdrawals, w.Ntfy.Object, NullLogger<PrepaFeeService>.Instance);
        w.Services = new ServiceCollection().AddSingleton(w.Ntfy.Object).AddSingleton<Backend.Data.ApplicationDbContext>(w.Db).BuildServiceProvider();
        return w;
    }

    private static PrepaFeesController Ctl(World w, User u) => new(w.Db, w.Fees, w.Wallet)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = Principal(u.Id, u.Role!), RequestServices = w.Services } },
    };

    private static PrepaFeesController.ScheduleRequest Tranches(params (string Label, decimal Amount, DateTime Due)[] t) =>
        new(t.Select(x => new PrepaFeesController.TrancheInput(x.Label, x.Amount, x.Due)).ToList());

    private static async Task<World> WithSchedule()
    {
        var w = Build();
        var ok = await Ctl(w, w.Account).SetSchedule(w.Session.Id.ToString(), Tranches(
            ("Inscription", 30_000, DateTime.UtcNow.Date.AddDays(-5)),
            ("Solde", 70_000, DateTime.UtcNow.Date.AddDays(2))));
        Assert.Equal(200, Status(ok));
        return w;
    }

    private static Task<bool> Webhook(World w, PrepaFeePayment p, string status) =>
        w.Fees.TryHandleNotchPayWebhookAsync("evt", "payment.complete", new NotchPayWebhookTransaction { Reference = p.NotchpayReference, Status = status });

    // ── Échéancier ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Echeancier_controles_mise_a_jour_en_place_et_suppression()
    {
        var w = Build();
        var c = Ctl(w, w.Account);
        var sid = w.Session.Id.ToString();
        var demain = DateTime.UtcNow.Date.AddDays(1);
        Assert.Equal(400, Status(await c.SetSchedule(sid, Tranches(("", 1000, demain)))));
        Assert.Equal(400, Status(await c.SetSchedule(sid, Tranches(("A", 1000.5m, demain)))));
        Assert.Equal(400, Status(await c.SetSchedule(sid, Tranches(("A", 0, demain)))));
        Assert.Equal(400, Status(await c.SetSchedule(sid, Tranches(("A", 1000, default)))));
        Assert.Equal(400, Status(await c.SetSchedule(sid, new(Enumerable.Range(0, 13).Select(i => new PrepaFeesController.TrancheInput($"T{i}", 1000, demain)).ToList()))));
        Assert.Equal(404, Status(await Ctl(w, w.Other).SetSchedule(sid, Tranches(("A", 1000, demain)))));
        Assert.IsType<ForbidResult>(await Ctl(w, w.Candidates[0]).SetSchedule(sid, Tranches(("A", 1000, demain))));
        Assert.Empty(w.Db.PrepaFeeSchedules);

        Assert.Equal(200, Status(await c.SetSchedule(sid, Tranches(("Solde", 70_000, demain.AddDays(30)), ("Inscription", 30_000, demain)))));
        var premiere = w.Db.PrepaFeeInstallments.OrderBy(i => i.SortOrder).ToList();
        Assert.Equal(new[] { "Inscription", "Solde" }, premiere.Select(i => i.Label));
        var idInscription = premiere[0].Id;

        // Changement de montant : la tranche garde son identifiant ; une tranche en moins est retirée.
        Assert.Equal(200, Status(await c.SetSchedule(sid, Tranches(("Inscription", 25_000, demain)))));
        var apres = w.Db.PrepaFeeInstallments.ToList();
        Assert.Single(apres);
        Assert.Equal((idInscription, 25_000m), (apres[0].Id, apres[0].AmountXaf));

        // Un paiement existe : la suppression des frais est refusée.
        Assert.Equal(200, Status(await c.RecordOffline(sid, new(w.Candidates[1].Id, 5_000, "cash", null, null))));
        Assert.Equal(409, Status(await c.SetSchedule(sid, new(new()))));
    }

    // ── Paiement en ligne ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Paiement_en_ligne_par_le_parent_credite_l_etablissement_sans_commission()
    {
        var w = await WithSchedule();
        var gid = w.Session.Id.ToString();
        var parent = Ctl(w, w.Parent);
        var child = w.Candidates[0].Id.ToString();

        Assert.Equal(404, Status(await Ctl(w, w.Stranger).Pay(new(gid, child, 10_000, "677000001"))));
        Assert.Equal(400, Status(await parent.Pay(new(gid, child, 50, "677000001"))));
        Assert.Equal(400, Status(await parent.Pay(new(gid, child, 100_001, "677000001"))));
        Assert.Equal(400, Status(await parent.Pay(new(gid, child, 10_000, "12345"))));
        Assert.IsType<ForbidResult>(await Ctl(w, w.Account).Pay(new(gid, null, 10_000, "677000001")));

        Assert.Equal(200, Status(await parent.Pay(new(gid, child, 40_000, "699000001"))));
        var p = w.Db.PrepaFeePayments.Single();
        Assert.Equal((PrepaFeePayment.Online, PrepaFeePayment.Pending, w.Parent.Id, "237699000001"), (p.Method, p.Status, p.PayerUserId, p.Phone));
        w.NotchPay.Verify(n => n.InitiatePaymentAsync("237699000001", 40_000, p.Id, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), "cm.orange", "PFEE"), Times.Once);

        // En attente : le reste payable tient compte du paiement en cours.
        Assert.Equal(400, Status(await parent.Pay(new(gid, child, 60_001, "699000001"))));

        Assert.True(await Webhook(w, p, "complete"));
        Assert.True(await Webhook(w, p, "complete")); // rejoué : sans double crédit
        p = w.Db.PrepaFeePayments.Single();
        Assert.Equal(PrepaFeePayment.Paid, p.Status);
        Assert.NotNull(p.PaidAt);
        var holder = w.Db.Institutions.Single(i => i.Id == w.Inst.Id).WalletOwnerUserId!.Value;
        Assert.Equal(w.Account.Id, holder);
        Assert.Equal(40_000m, await w.Wallet.GetAvailableAsync(holder));
        Assert.Equal(40_000m, await PrepaFeeLedger.AvailableAsync(w.Db, w.Inst.Id));

        // Autre référence : pas pour ce service.
        Assert.False(await w.Fees.TryHandleNotchPayWebhookAsync("e", "t", new NotchPayWebhookTransaction { Reference = "SESS-1-2", Status = "complete" }));

        // Vue du parent : 40 000 payés, l'inscription (30 000) couverte, 10 000 sur le solde.
        var mine = Body(await parent.Mine(child)).GetProperty("data")[0];
        Assert.Equal(40_000, mine.GetProperty("status").GetProperty("paidXaf").GetDecimal());
        Assert.Equal(60_000, mine.GetProperty("status").GetProperty("remainingXaf").GetDecimal());
        Assert.Equal("Solde", mine.GetProperty("status").GetProperty("next").GetProperty("label").GetString());
        Assert.Equal(404, Status(await Ctl(w, w.Stranger).Mine(child)));
    }

    [Fact]
    public async Task Paiement_echoue_ou_abandonne_ne_credite_rien()
    {
        var w = await WithSchedule();
        var gid = w.Session.Id.ToString();
        Assert.Equal(200, Status(await Ctl(w, w.Candidates[1]).Pay(new(gid, null, 30_000, "677000002"))));
        var p = w.Db.PrepaFeePayments.Single();
        Assert.True(await Webhook(w, p, "failed"));
        Assert.Equal(PrepaFeePayment.Failed, w.Db.PrepaFeePayments.Single().Status);
        Assert.Equal(0m, await PrepaFeeLedger.AvailableAsync(w.Db, w.Inst.Id));

        // Sans réponse du fournisseur pendant plus de deux heures : abandonné.
        Assert.Equal(200, Status(await Ctl(w, w.Candidates[2]).Pay(new(gid, null, 30_000, "677000003"))));
        var q = w.Db.PrepaFeePayments.Single(x => x.StudentId == w.Candidates[2].Id);
        w.NotchPay.Setup(n => n.GetTransactionStatusAsync(It.IsAny<string>())).ReturnsAsync(new NotchPayTransaction { Status = "pending" });
        Assert.Equal(0, await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddMinutes(30)));
        Assert.Equal(1, await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddHours(3)));
        Assert.Equal(PrepaFeePayment.Failed, w.Db.PrepaFeePayments.Single(x => x.Id == q.Id).Status);
    }

    [Fact]
    public async Task Rattrapage_d_un_paiement_confirme_chez_le_fournisseur()
    {
        var w = await WithSchedule();
        Assert.Equal(200, Status(await Ctl(w, w.Candidates[1]).Pay(new(w.Session.Id.ToString(), null, 30_000, "677000002"))));
        w.NotchPay.Setup(n => n.GetTransactionStatusAsync(It.IsAny<string>())).ReturnsAsync(new NotchPayTransaction { Status = "complete" });
        Assert.Equal(1, await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddMinutes(15)));
        Assert.Equal(PrepaFeePayment.Paid, w.Db.PrepaFeePayments.Single().Status);
        Assert.Equal(30_000m, await w.Wallet.GetAvailableAsync(w.Account.Id));
    }

    // ── Vérification avant échec, confirmation tardive, montant (31/12) ─────────────────────────────────────

    private static async Task<(World W, PrepaFeePayment P)> WithPending(decimal amount = 30_000)
    {
        var w = await WithSchedule();
        Assert.Equal(200, Status(await Ctl(w, w.Candidates[1]).Pay(new(w.Session.Id.ToString(), null, amount, "677000002"))));
        return (w, w.Db.PrepaFeePayments.Single());
    }

    private static void Provider(World w, string status, decimal? amount = 30_000) =>
        w.NotchPay.Setup(n => n.GetTransactionStatusAsync(It.IsAny<string>())).ReturnsAsync(() => new NotchPayTransaction { Status = status, Amount = amount, Currency = "XAF" });

    private static int AdminAlerts(World w, string title) =>
        w.Ntfy.Invocations.Count(i => i.Method.Name == "PublishAdminAsync" && ((string)i.Arguments[0]).Contains(title));

    [Fact]
    public async Task NotchPay_muet_ne_fait_pas_echouer_les_frais_avant_une_journee()
    {
        var (w, p) = await WithPending();
        w.NotchPay.Setup(n => n.GetTransactionStatusAsync(It.IsAny<string>())).ThrowsAsync(new System.Net.Http.HttpRequestException("indisponible"));
        Assert.Equal(0, await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddHours(5)));
        Assert.Equal(PrepaFeePayment.Pending, w.Db.PrepaFeePayments.Single().Status);
        Assert.Equal(1, await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddHours(27)));
        await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddHours(28));
        Assert.Equal(PrepaFeePayment.Failed, w.Db.PrepaFeePayments.Single().Status);
        Assert.Equal(1, AdminAlerts(w, "non vérifié"));
        // NotchPay revient et annonce l'encaissement.
        Provider(w, "complete");
        Assert.Equal(1, await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddHours(29)));
        Assert.Equal(30_000m, await w.Wallet.GetAvailableAsync(w.Account.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Une_confirmation_tardive_est_creditee_une_seule_fois(bool webhook)
    {
        var (w, p) = await WithPending();
        Assert.True(await Webhook(w, p, "failed"));
        Provider(w, "complete");
        for (var i = 0; i < 2; i++)
        {
            if (webhook) await Webhook(w, p, "complete");
            else await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddHours(3));
        }
        Assert.Equal(PrepaFeePayment.Paid, w.Db.PrepaFeePayments.Single().Status);
        Assert.Equal(30_000m, await w.Wallet.GetAvailableAsync(w.Account.Id));
        Assert.Equal(0, AdminAlerts(w, "plus que"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Un_montant_different_ne_credite_rien_et_alerte_une_seule_fois(bool webhook)
    {
        var (w, p) = await WithPending();
        Provider(w, "complete", 500);
        for (var i = 0; i < 2; i++)
        {
            if (webhook) Assert.True(await w.Fees.TryHandleNotchPayWebhookAsync("e", "t", new NotchPayWebhookTransaction { Reference = p.NotchpayReference, Status = "complete", Amount = 500, Currency = "XAF" }));
            else await w.Fees.ReconcilePendingAsync(DateTime.UtcNow.AddMinutes(30));
        }
        Assert.Equal(PrepaFeePayment.Pending, w.Db.PrepaFeePayments.Single().Status);
        Assert.Equal(0m, await w.Wallet.GetAvailableAsync(w.Account.Id));
        Assert.Equal(1, AdminAlerts(w, "Écart de montant"));
    }

    [Fact]
    public async Task Une_confirmation_tardive_qui_depasse_le_total_est_creditee_et_signalee()
    {
        var (w, p) = await WithPending(100_000);
        Assert.True(await Webhook(w, p, "failed"));
        Assert.Equal(200, Status(await Ctl(w, w.Candidates[1]).Pay(new(w.Session.Id.ToString(), null, 100_000, "677000002"))));
        var second = w.Db.PrepaFeePayments.Single(x => x.Id != p.Id);
        Assert.True(await Webhook(w, second, "complete"));
        Assert.True(await Webhook(w, p, "complete"));
        Assert.True(await Webhook(w, p, "complete"));
        Assert.Equal(200_000m, await w.Wallet.GetAvailableAsync(w.Account.Id));
        Assert.Equal(1, AdminAlerts(w, "plus que"));
    }

    [Fact]
    public async Task La_notification_au_format_marchand_retrouve_les_frais()
    {
        var (w, p) = await WithPending();
        p.NotchpayReference = "trx.ABC";
        await w.Db.SaveChangesAsync();
        Provider(w, "complete");
        var payload = PaymentsController.ReadDataFormatPayload($$$"""{"id":"e","type":"payment.complete","data":{"reference":"trx.ABC","trxref":"PFEE-{{{p.Id}}}-1","amount":30000,"currency":"XAF","status":"complete"}}""")!;
        Assert.True(await w.Fees.TryHandleNotchPayWebhookAsync("e", "t", payload.Transaction!));
        Assert.Equal(PrepaFeePayment.Paid, w.Db.PrepaFeePayments.Single().Status);
    }

    // ── Hors ligne ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Paiement_hors_ligne_note_puis_retire_sans_mouvement_d_argent()
    {
        var w = await WithSchedule();
        var c = Ctl(w, w.Account);
        var sid = w.Session.Id.ToString();
        Assert.Equal(400, Status(await c.RecordOffline(sid, new(w.Candidates[0].Id, 10_000, "cheque", null, null))));
        Assert.Equal(400, Status(await c.RecordOffline(sid, new(w.Candidates[0].Id, 100_001, "cash", null, null))));
        Assert.Equal(404, Status(await c.RecordOffline(sid, new(w.Parent.Id, 10_000, "cash", null, null))));
        Assert.Equal(404, Status(await Ctl(w, w.Other).RecordOffline(sid, new(w.Candidates[0].Id, 10_000, "cash", null, null))));

        Assert.Equal(200, Status(await c.RecordOffline(sid, new(w.Candidates[0].Id, 30_000, "momo_direct", "Reçu n° 12", null))));
        var p = w.Db.PrepaFeePayments.Single();
        Assert.Equal((PrepaFeePayment.Paid, w.Account.Id), (p.Status, p.RecordedByUserId));
        Assert.Equal(0m, await w.Wallet.GetAvailableAsync(w.Account.Id));
        Assert.Equal(0m, await PrepaFeeLedger.AvailableAsync(w.Db, w.Inst.Id));

        var cand = Body(await c.Overview()).GetProperty("data").GetProperty("sessions")[0].GetProperty("candidates")
            .EnumerateArray().Single(x => x.GetProperty("studentId").GetInt32() == w.Candidates[0].Id);
        Assert.Equal(30_000, cand.GetProperty("status").GetProperty("paidXaf").GetDecimal());

        // Remboursement : réservé aux paiements en ligne ; un paiement noté se retire.
        Assert.Equal(400, Status(await c.Refund(p.PublicId.ToString(), new("Erreur"))));
        Assert.Equal(404, Status(await Ctl(w, w.Other).DeleteOffline(p.PublicId.ToString())));
        Assert.Equal(200, Status(await c.DeleteOffline(p.PublicId.ToString())));
        Assert.Empty(w.Db.PrepaFeePayments);
    }

    // ── Sorties : remboursement et retrait plafonnés par les frais encaissés ─────────────────────────────

    private static async Task<PrepaFeePayment> PaidOnline(World w, User payer, decimal amount, string phone, string? child = null)
    {
        Assert.Equal(200, Status(await Ctl(w, payer).Pay(new(w.Session.Id.ToString(), child, amount, phone))));
        var p = w.Db.PrepaFeePayments.OrderByDescending(x => x.Id).First();
        Assert.True(await Webhook(w, p, "complete"));
        return w.Db.PrepaFeePayments.Single(x => x.Id == p.Id);
    }

    /// <summary>Le fournisseur annonce l'échec du transfert : le service de retrait restitue les fonds réservés.</summary>
    private static async Task TransferFails(World w, int withdrawalId)
    {
        w.NotchPay.Setup(n => n.GetTransferAsync(It.IsAny<string>()))
            .ReturnsAsync((string reference) => new NotchPayTransfer { Id = $"trf_{reference}", Reference = reference, Status = "failed", FailureReason = "test" });
        await w.Withdrawals.SyncAsync(withdrawalId);
    }

    [Fact]
    public async Task Retrait_plafonne_par_les_frais_encaisses_pas_par_le_solde()
    {
        var w = await WithSchedule();
        await PaidOnline(w, w.Candidates[1], 30_000, "677000002");
        // Crédit non retirable (par exemple une recharge) sur le même portefeuille : ne s'ajoute pas au plafond.
        await w.Wallet.PostAsync(new WalletEntry(w.Account.Id, WalletEntryTypes.AdminCredit, 50_000, "credit-test", "Crédit de test", OwnerType: WalletOwnerTypes.Institution));
        var c = Ctl(w, w.Account);

        Assert.Equal(402, Status(await c.Payout(new("mtn", "677999999", 30_001, "p-1"))));
        Assert.IsType<ForbidResult>(await Ctl(w, w.Parent).Payout(new("mtn", "677999999", 1000, "p-x")));
        Assert.Equal(200, Status(await c.Payout(new("mtn", "677999999", 20_000, "p-2"))));
        Assert.Equal(10_000m, await PrepaFeeLedger.AvailableAsync(w.Db, w.Inst.Id));
        Assert.Equal(60_000m, await w.Wallet.GetAvailableAsync(w.Account.Id));
        Assert.Equal(402, Status(await c.Payout(new("mtn", "677999999", 10_001, "p-3"))));

        // Transfert en échec : les frais redeviennent retirables.
        await TransferFails(w, w.Db.Withdrawals.Single().Id);
        Assert.Equal(WithdrawalStatus.Failed, w.Db.Withdrawals.Single().Status);
        Assert.Equal(30_000m, await PrepaFeeLedger.AvailableAsync(w.Db, w.Inst.Id));
        Assert.Equal(80_000m, await w.Wallet.GetAvailableAsync(w.Account.Id));

        var data = Body(await c.Overview()).GetProperty("data");
        Assert.Equal(30_000, data.GetProperty("withdrawableXaf").GetDecimal());
        Assert.Equal("payout", data.GetProperty("payouts")[0].GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Remboursement_vers_le_numero_qui_a_paye_une_seule_fois()
    {
        var w = await WithSchedule();
        var p = await PaidOnline(w, w.Parent, 30_000, "699000001", w.Candidates[0].Id.ToString());
        var c = Ctl(w, w.Account);
        var id = p.PublicId.ToString();

        Assert.Equal(400, Status(await c.Refund(id, new("  "))));
        Assert.Equal(404, Status(await Ctl(w, w.Other).Refund(id, new("Désistement"))));
        Assert.Equal(200, Status(await c.Refund(id, new("Désistement"))));
        p = w.Db.PrepaFeePayments.Single();
        Assert.Equal((PrepaFeePayment.Refunded, "Désistement"), (p.Status, p.RefundReason));
        var wd = w.Db.Withdrawals.Single();
        Assert.Equal(("237699000001", "orange", 30_000m), (wd.Phone, wd.Operator, wd.AmountXaf));
        Assert.Equal(0m, await PrepaFeeLedger.AvailableAsync(w.Db, w.Inst.Id));
        Assert.Equal(409, Status(await c.Refund(id, new("Encore"))));
        w.Ntfy.Verify(n => n.PublishAsync($"winplus-user-{w.Parent.Id}", "Frais remboursés", It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string[]?>(), w.Parent.Id, "PrepaFeePayment", It.IsAny<string?>(), It.IsAny<int?>()), Times.Once);

        // Reste à payer de l'enfant : le paiement remboursé ne compte plus.
        var mine = Body(await Ctl(w, w.Parent).Mine(w.Candidates[0].Id.ToString())).GetProperty("data")[0];
        Assert.Equal(0, mine.GetProperty("status").GetProperty("paidXaf").GetDecimal());

        // Transfert de remboursement en échec : le remboursement peut être relancé.
        await TransferFails(w, wd.Id);
        Assert.Equal(200, Status(await c.Refund(id, new("Désistement, nouvel essai"))));
        Assert.Equal(2, w.Db.Withdrawals.Count());
    }

    // ── Rappels ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Rappels_avant_et_apres_echeance_une_fois_au_candidat_et_aux_parents()
    {
        var w = await WithSchedule();
        // Candidat 1 a tout payé hors ligne : aucun rappel.
        Assert.Equal(200, Status(await Ctl(w, w.Account).RecordOffline(w.Session.Id.ToString(), new(w.Candidates[1].Id, 100_000, "cash", null, null))));

        var envoyes = await w.Fees.SendRemindersAsync(DateTime.UtcNow);
        // Candidats 0 et 2 : « late » (inscription passée) et « soon » (solde dans 2 jours).
        Assert.Equal(4, envoyes);
        Assert.Equal(0, await w.Fees.SendRemindersAsync(DateTime.UtcNow));
        Assert.DoesNotContain(w.Db.PrepaFeeReminders, r => r.StudentId == w.Candidates[1].Id);
        // Le parent du candidat 0 reçoit aussi les deux rappels.
        w.Ntfy.Verify(n => n.PublishAsync($"winplus-user-{w.Parent.Id}", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string[]?>(), w.Parent.Id, "PrepaFeeReminder", It.IsAny<string?>(), It.IsAny<int?>()), Times.Exactly(2));
    }
}
