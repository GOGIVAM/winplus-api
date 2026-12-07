using Backend.Controllers;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>Action sur les frais de prépa refusée, avec un message exploitable.</summary>
public sealed class PrepaFeeException : Exception
{
    public int HttpStatus { get; }
    public PrepaFeeException(int httpStatus, string message) : base(message) => HttpStatus = httpStatus;
}

/// <summary>
/// Frais de session de prépa (lot 3 étape 12, décisions de Georges du 07/12/2026) : paiement en ligne par Mobile
/// Money (NotchPay, référence « PFEE- ») par le candidat ou un parent relié, crédité au portefeuille de
/// l'établissement sans commission ; paiements notés hors ligne ; remboursement d'un paiement en ligne et retrait
/// des frais encaissés par l'établissement (seuls ces frais sortent de son portefeuille) ; rattrapage des
/// paiements restés en attente ; rappels avant et après chaque échéance.
/// </summary>
public interface IPrepaFeeService
{
    Task<PrepaFeePayment> InitiateOnlineAsync(int payerUserId, string? payerRole, int groupId, int studentId, decimal amountXaf, string? phone);
    Task<bool> TryHandleNotchPayWebhookAsync(string eventId, string eventType, NotchPayWebhookTransaction transaction);
    Task<PrepaFeePayment> RefundAsync(int institutionUserId, int paymentId, string? reason);
    Task<Withdrawal> PayoutAsync(int institutionUserId, string? operatorCode, string? phone, decimal amountXaf, string? clientRequestId);
    Task<int> ReconcilePendingAsync(DateTime now);
    Task<int> SendRemindersAsync(DateTime today);
}

public sealed class PrepaFeeService : IPrepaFeeService
{
    public const string ReferencePrefix = "PFEE";
    public const decimal MinimumOnlineXaf = 100m;
    /// <summary>Un paiement en ligne sans issue au-delà de ce délai est considéré comme abandonné.</summary>
    public static readonly TimeSpan AbandonedAfter = TimeSpan.FromHours(2);
    /// <summary>Rappel « bientôt » : la tranche arrive à échéance dans ce nombre de jours au plus.</summary>
    public const int RemindDaysBefore = 3;

    private readonly ApplicationDbContext _db;
    private readonly INotchPayService _notchPay;
    private readonly IWalletService _wallet;
    private readonly IWithdrawalService _withdrawals;
    private readonly INtfyService _ntfy;
    private readonly ILogger<PrepaFeeService> _logger;

    public PrepaFeeService(ApplicationDbContext db, INotchPayService notchPay, IWalletService wallet, IWithdrawalService withdrawals,
        INtfyService ntfy, ILogger<PrepaFeeService> logger)
    {
        _db = db;
        _notchPay = notchPay;
        _wallet = wallet;
        _withdrawals = withdrawals;
        _ntfy = ntfy;
        _logger = logger;
    }

    public static string RevenueKey(int paymentId) => $"prepa_fee:{paymentId}";

    /// <summary>Total payé (paiements « paid ») et en attente d'un candidat sur un échéancier.</summary>
    public static async Task<(decimal Paid, decimal Pending)> TotalsAsync(ApplicationDbContext db, int scheduleId, int studentId)
    {
        var rows = await db.PrepaFeePayments.AsNoTracking()
            .Where(p => p.ScheduleId == scheduleId && p.StudentId == studentId && (p.Status == PrepaFeePayment.Paid || p.Status == PrepaFeePayment.Pending))
            .Select(p => new { p.Status, p.AmountXaf }).ToListAsync();
        return (rows.Where(r => r.Status == PrepaFeePayment.Paid).Sum(r => r.AmountXaf), rows.Where(r => r.Status == PrepaFeePayment.Pending).Sum(r => r.AmountXaf));
    }

    public async Task<PrepaFeePayment> InitiateOnlineAsync(int payerUserId, string? payerRole, int groupId, int studentId, decimal amountXaf, string? phone)
    {
        var schedule = await _db.PrepaFeeSchedules.AsNoTracking().Include(s => s.Installments).FirstOrDefaultAsync(s => s.GroupId == groupId)
            ?? throw new PrepaFeeException(404, "Aucun frais n'est fixé pour cette session.");
        var member = await _db.StudyGroupMembers.AsNoTracking()
            .AnyAsync(m => m.StudyGroupId == groupId && m.UserId == studentId && m.Role != InstitutionTeachersController.TeacherRole);
        if (!member) throw new PrepaFeeException(404, "Session introuvable.");
        if (payerUserId != studentId)
        {
            var linked = payerRole == "parent" && await _db.ParentStudentLinks.AsNoTracking()
                .AnyAsync(l => l.ParentId == payerUserId && l.StudentId == studentId && l.Status == "accepted");
            if (!linked) throw new PrepaFeeException(404, "Enfant introuvable.");
        }

        if (amountXaf != decimal.Truncate(amountXaf)) throw new PrepaFeeException(400, "Le montant doit être un nombre entier de FCFA.");
        if (amountXaf < MinimumOnlineXaf) throw new PrepaFeeException(400, "Le paiement en ligne est d'au moins 100 FCFA.");
        var (paid, pending) = await TotalsAsync(_db, schedule.Id, studentId);
        var remaining = schedule.Installments.Sum(i => i.AmountXaf) - paid - pending;
        if (remaining <= 0) throw new PrepaFeeException(409, "Il ne reste rien à payer (un paiement est peut-être en attente de confirmation).");
        if (amountXaf > remaining) throw new PrepaFeeException(400, $"Le montant dépasse le reste à payer ({remaining:0} FCFA).");

        var normalized = PhoneNumbers.CameroonMobileOrNull(phone)
            ?? throw new PrepaFeeException(400, "Numéro Mobile Money invalide : 9 chiffres commençant par 6 (ex. 6XXXXXXXX).");

        var group = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == groupId).Select(g => new { g.Name }).FirstAsync();
        var payer = await _db.Users.AsNoTracking().Where(u => u.Id == payerUserId).Select(u => new { u.Email, u.FirstName, u.LastName }).FirstOrDefaultAsync();
        var email = payer?.Email ?? $"user{payerUserId}@winplus.cm";
        var name = $"{payer?.FirstName} {payer?.LastName}".Trim();
        if (string.IsNullOrWhiteSpace(name)) name = email.Split('@')[0];

        var payment = new PrepaFeePayment
        {
            InstitutionId = schedule.InstitutionId, ScheduleId = schedule.Id, GroupId = groupId, StudentId = studentId,
            AmountXaf = amountXaf, Method = PrepaFeePayment.Online, Status = PrepaFeePayment.Pending,
            PayerUserId = payerUserId, Phone = normalized,
        };
        _db.PrepaFeePayments.Add(payment);
        await _db.SaveChangesAsync();
        try
        {
            var result = await _notchPay.InitiatePaymentAsync(normalized, amountXaf, payment.Id, $"WinPlus  Frais · {group.Name}",
                email, name, PhoneNumbers.CameroonMobileMoneyChannel(normalized), ReferencePrefix);
            payment.NotchpayReference = result.Transaction?.Reference;
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Échec de l'initiation du paiement des frais {PaymentId}", payment.Id);
            payment.Status = PrepaFeePayment.Failed;
            await _db.SaveChangesAsync();
            throw new PrepaFeeException(502, "Impossible d'initier le paiement Mobile Money. Réessayez.");
        }
        return payment;
    }

    private static string? MapNotchPayStatus(string? status) => (status ?? string.Empty).ToLowerInvariant() switch
    {
        "complete" or "completed" or "success" or "successful" => PrepaFeePayment.Paid,
        "failed" or "failure" or "canceled" or "cancelled" or "rejected" or "expired" => PrepaFeePayment.Failed,
        _ => null,
    };

    public async Task<bool> TryHandleNotchPayWebhookAsync(string eventId, string eventType, NotchPayWebhookTransaction transaction)
    {
        if (string.IsNullOrEmpty(transaction.Reference) || !transaction.Reference.StartsWith($"{ReferencePrefix}-")) return false;
        var payment = await _db.PrepaFeePayments.FirstOrDefaultAsync(p => p.NotchpayReference == transaction.Reference);
        if (payment == null)
        {
            _logger.LogWarning("Paiement de frais de prépa introuvable pour la référence {Ref}", transaction.Reference);
            return true;
        }
        await ApplyAsync(payment, MapNotchPayStatus(transaction.Status));
        return true;
    }

    /// <summary>Applique l'issue d'un paiement en ligne encore en attente (sans effet sur un paiement déjà terminé).</summary>
    private async Task ApplyAsync(PrepaFeePayment payment, string? outcome)
    {
        if (payment.Status != PrepaFeePayment.Pending || outcome == null) return;
        payment.Status = outcome;
        if (outcome == PrepaFeePayment.Paid) payment.PaidAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        if (outcome != PrepaFeePayment.Paid) return;

        await CreditAsync(payment);
        var group = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == payment.GroupId).Select(g => new { g.Name, g.OwnerId }).FirstOrDefaultAsync();
        var amount = $"{payment.AmountXaf:0}";
        try
        {
            if (payment.PayerUserId is int payer)
                await _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{payer}",
                    new("Paiement des frais confirmé", "Fee payment confirmed"),
                    new($"{amount} FCFA payés pour « {group?.Name} ».", $"{amount} FCFA paid for \"{group?.Name}\"."),
                    userId: payer, type: "PrepaFeePayment", relatedEntityType: "PrepaFeePayment", relatedEntityId: payment.Id);
            if (group != null)
                await _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{group.OwnerId}",
                    new("Frais reçus", "Fees received"),
                    new($"{amount} FCFA reçus en Mobile Money pour « {group.Name} », crédités sur votre portefeuille WinPlus.",
                        $"{amount} FCFA received by Mobile Money for \"{group.Name}\", credited to your WinPlus wallet."),
                    userId: group.OwnerId, type: "PrepaFeePayment", relatedEntityType: "PrepaFeePayment", relatedEntityId: payment.Id);
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Paiement de frais {PaymentId} confirmé, notification non envoyée", payment.Id); }
    }

    /// <summary>Crédit du portefeuille de l'établissement (titulaire), sans commission. Idempotent (clé prepa_fee:{id}).</summary>
    private async Task CreditAsync(PrepaFeePayment payment)
    {
        try
        {
            var ownerId = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == payment.GroupId).Select(g => g.OwnerId).FirstAsync();
            var holder = await InstitutionWallet.ResolveHolderAsync(_db, payment.InstitutionId, ownerId);
            var groupName = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == payment.GroupId).Select(g => g.Name).FirstAsync();
            await _wallet.PostAsync(new WalletEntry(holder, WalletEntryTypes.PrepaFeeRevenue, payment.AmountXaf, RevenueKey(payment.Id),
                $"Frais de session : {groupName}", "PrepaFeePayment", payment.Id, OwnerType: WalletOwnerTypes.Institution));
        }
        catch (Exception ex) { _logger.LogError(ex, "Frais {PaymentId} payés mais non crédités (rattrapage au prochain passage)", payment.Id); }
    }

    private async Task<(int InstitutionId, int UserId)> InstitutionOfAsync(int institutionUserId)
    {
        var me = await _db.Users.AsNoTracking().Where(u => u.Id == institutionUserId).Select(u => new { u.Role, u.InstitutionId }).FirstOrDefaultAsync();
        if (me?.Role != "institution" || me.InstitutionId is not int iid) throw new PrepaFeeException(403, "Réservé aux comptes d'établissement.");
        return (iid, institutionUserId);
    }

    private static string OperatorOf(string phone) => PhoneNumbers.CameroonMobileMoneyChannel(phone) == "cm.orange" ? "orange" : "mtn";

    public async Task<PrepaFeePayment> RefundAsync(int institutionUserId, int paymentId, string? reason)
    {
        var (iid, me) = await InstitutionOfAsync(institutionUserId);
        var payment = await _db.PrepaFeePayments.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paymentId && p.InstitutionId == iid)
            ?? throw new PrepaFeeException(404, "Paiement introuvable.");
        if (payment.Method != PrepaFeePayment.Online) throw new PrepaFeeException(400, "Seul un paiement en ligne se rembourse ici ; un paiement noté se retire de la liste.");
        if (payment.Status == PrepaFeePayment.Refunded)
        {
            var w = payment.RefundWithdrawalId is int wid ? await _db.Withdrawals.AsNoTracking().FirstOrDefaultAsync(x => x.Id == wid) : null;
            if (w == null || (w.Status != WithdrawalStatus.Failed && w.Status != WithdrawalStatus.Cancelled))
                throw new PrepaFeeException(409, "Paiement déjà remboursé.");
        }
        else if (payment.Status != PrepaFeePayment.Paid) throw new PrepaFeeException(409, "Seul un paiement confirmé se rembourse.");
        var why = (reason ?? "").Trim();
        if (why.Length == 0) throw new PrepaFeeException(400, "Indiquez le motif du remboursement.");
        if (payment.Phone == null) throw new PrepaFeeException(409, "Numéro du paiement inconnu : remboursez hors WinPlus.");

        var holder = await InstitutionWallet.ResolveHolderAsync(_db, iid, me);
        try
        {
            await _withdrawals.RequestPrepaFeeOutflowAsync(holder, OperatorOf(payment.Phone), payment.Phone, payment.AmountXaf,
                $"prepa-refund-{payment.Id}-{payment.RefundWithdrawalId ?? 0}",
                new PrepaFeePayout { InstitutionId = iid, Kind = PrepaFeePayout.KindRefund, PaymentId = payment.Id, RequestedByUserId = me },
                $"Remboursement des frais, paiement #{payment.Id} : {why}");
        }
        catch (WithdrawalRejectedException ex) { throw new PrepaFeeException(ex.HttpStatus, ex.Message); }

        var row = await _db.PrepaFeePayments.FirstAsync(p => p.Id == payment.Id);
        row.RefundReason = why.Length > 300 ? why[..300] : why;
        row.RefundedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        if (row.PayerUserId is int payer)
        {
            try
            {
                await _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{payer}",
                    new("Frais remboursés", "Fees refunded"),
                    new($"{row.AmountXaf:0} FCFA vous sont renvoyés en Mobile Money par l'établissement.",
                        $"{row.AmountXaf:0} FCFA are being sent back to your Mobile Money by the school."),
                    userId: payer, type: "PrepaFeePayment", relatedEntityType: "PrepaFeePayment", relatedEntityId: row.Id);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Remboursement {PaymentId} non notifié", row.Id); }
        }
        return row;
    }

    public async Task<Withdrawal> PayoutAsync(int institutionUserId, string? operatorCode, string? phone, decimal amountXaf, string? clientRequestId)
    {
        var (iid, me) = await InstitutionOfAsync(institutionUserId);
        var holder = await InstitutionWallet.ResolveHolderAsync(_db, iid, me);
        try
        {
            var r = await _withdrawals.RequestPrepaFeeOutflowAsync(holder, operatorCode, phone, amountXaf, clientRequestId,
                new PrepaFeePayout { InstitutionId = iid, Kind = PrepaFeePayout.KindPayout, RequestedByUserId = me },
                "Retrait des frais de prépa encaissés");
            return r.Withdrawal;
        }
        catch (WithdrawalRejectedException ex) { throw new PrepaFeeException(ex.HttpStatus, ex.Message); }
    }

    public async Task<int> ReconcilePendingAsync(DateTime now)
    {
        var pending = await _db.PrepaFeePayments
            .Where(p => p.Method == PrepaFeePayment.Online && p.Status == PrepaFeePayment.Pending && p.CreatedAt < now.AddMinutes(-10))
            .OrderBy(p => p.Id).Take(100).ToListAsync();
        var done = 0;
        foreach (var p in pending)
        {
            string? outcome = null;
            if (p.NotchpayReference != null)
            {
                try { outcome = MapNotchPayStatus((await _notchPay.GetTransactionStatusAsync(p.NotchpayReference))?.Status); }
                catch (Exception ex) { _logger.LogWarning(ex, "Statut NotchPay illisible pour les frais {PaymentId}", p.Id); }
            }
            if (outcome == null && p.CreatedAt < now - AbandonedAfter) outcome = PrepaFeePayment.Failed;
            if (outcome == null) continue;
            await ApplyAsync(p, outcome);
            done++;
        }
        // Rattrapage d'un crédit manqué (erreur passagère au moment de la confirmation).
        var paid = await _db.PrepaFeePayments.AsNoTracking()
            .Where(p => p.Method == PrepaFeePayment.Online && (p.Status == PrepaFeePayment.Paid || p.Status == PrepaFeePayment.Refunded) && p.PaidAt > now.AddDays(-7))
            .ToListAsync();
        foreach (var p in paid)
            if (await _wallet.FindByKeyAsync(RevenueKey(p.Id)) == null) await CreditAsync(p);
        return done;
    }

    public async Task<int> SendRemindersAsync(DateTime today)
    {
        var day = today.Date;
        var schedules = await _db.PrepaFeeSchedules.AsNoTracking().Include(s => s.Installments)
            .Where(s => s.Installments.Any(i => i.DueDate >= day.AddDays(-30) && i.DueDate <= day.AddDays(RemindDaysBefore)))
            .ToListAsync();
        var sent = 0;
        foreach (var s in schedules)
        {
            var group = await _db.StudyGroups.AsNoTracking().Where(g => g.Id == s.GroupId && g.IsActive).Select(g => new { g.Name }).FirstOrDefaultAsync();
            if (group == null) continue;
            var students = await _db.StudyGroupMembers.AsNoTracking()
                .Where(m => m.StudyGroupId == s.GroupId && m.Role != InstitutionTeachersController.TeacherRole).Select(m => m.UserId).ToListAsync();
            var tranches = s.Installments.Select(i => new PrepaFeeMath.Tranche(i.Id, i.Label, i.AmountXaf, i.DueDate)).ToList();
            foreach (var student in students)
            {
                var (paid, _) = await TotalsAsync(_db, s.Id, student);
                var status = PrepaFeeMath.Compute(tranches, paid, day);
                foreach (var t in status.Tranches.Where(t => !t.Paid))
                {
                    var kind = t.DueDate.Date < day ? "late" : t.DueDate.Date <= day.AddDays(RemindDaysBefore) ? "soon" : null;
                    if (kind == null) continue;
                    if (await _db.PrepaFeeReminders.AnyAsync(r => r.InstallmentId == t.Id && r.StudentId == student && r.Kind == kind)) continue;
                    _db.PrepaFeeReminders.Add(new PrepaFeeReminder { InstallmentId = t.Id, StudentId = student, Kind = kind });
                    await _db.SaveChangesAsync();
                    await RemindAsync(student, group.Name, t, kind);
                    sent++;
                }
            }
        }
        return sent;
    }

    private async Task RemindAsync(int studentId, string groupName, PrepaFeeMath.TrancheState t, string kind)
    {
        var due = t.AmountXaf - t.CoveredXaf;
        var date = t.DueDate.ToString("dd/MM/yyyy");
        LocalizedText title = kind == "late" ? new("Frais en retard", "Overdue fees") : new("Échéance des frais", "Fees due soon");
        LocalizedText message = kind == "late"
            ? new($"« {t.Label} » de « {groupName} » : {due:0} FCFA restaient à payer avant le {date}.",
                $"\"{t.Label}\" for \"{groupName}\": {due:0} FCFA were due by {date}.")
            : new($"« {t.Label} » de « {groupName} » : {due:0} FCFA à payer avant le {date}.",
                $"\"{t.Label}\" for \"{groupName}\": {due:0} FCFA due by {date}.");
        var parents = await _db.ParentStudentLinks.AsNoTracking().Where(l => l.StudentId == studentId && l.Status == "accepted").Select(l => l.ParentId).ToListAsync();
        foreach (var id in parents.Prepend(studentId).Distinct())
        {
            try
            {
                await _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{id}", title, message, userId: id,
                    type: "PrepaFeeReminder", relatedEntityType: "PrepaFeeInstallment", relatedEntityId: t.Id);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Rappel de frais {InstallmentId} non envoyé à {UserId}", t.Id, id); }
        }
    }
}

/// <summary>Passage périodique : rattrapage des paiements en ligne en attente (toutes les 15 min) et rappels d'échéance (une fois par jour).</summary>
public sealed class PrepaFeeMaintenanceService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<PrepaFeeMaintenanceService> _logger;
    private DateTime _lastReminders = DateTime.MinValue;

    public PrepaFeeMaintenanceService(IServiceScopeFactory scopes, ILogger<PrepaFeeMaintenanceService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopes.CreateScope();
                var svc = scope.ServiceProvider.GetRequiredService<IPrepaFeeService>();
                var now = DateTime.UtcNow;
                await svc.ReconcilePendingAsync(now);
                // Rappels une fois par jour, à partir de 8 h (heure du Cameroun, UTC+1).
                if (now.Date > _lastReminders.Date && now.Hour >= 7)
                {
                    await svc.SendRemindersAsync(now);
                    _lastReminders = now;
                }
            }
            catch (Exception ex) { _logger.LogError(ex, "Passage des frais de prépa en échec"); }
            try { await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
