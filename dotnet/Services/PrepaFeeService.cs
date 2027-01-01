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

    public async Task<bool> TryHandleNotchPayWebhookAsync(string eventId, string eventType, NotchPayWebhookTransaction transaction)
    {
        if (string.IsNullOrEmpty(transaction.Reference) || !transaction.Reference.StartsWith($"{ReferencePrefix}-")) return false;
        var payment = await _db.PrepaFeePayments.FirstOrDefaultAsync(p => p.NotchpayReference == transaction.Reference);
        if (payment == null && ModulePayments.IdFromReference(transaction.Reference, ReferencePrefix) is int id)
            payment = await _db.PrepaFeePayments.FirstOrDefaultAsync(p => p.Id == id && p.Method == PrepaFeePayment.Online);
        if (payment == null)
        {
            await ModulePayments.UnknownReferenceAsync(_db, _ntfy, _logger, transaction);
            return true;
        }
        await SettleAsync(payment, await ModulePayments.FromWebhookAsync(_notchPay, payment.NotchpayReference, transaction, _logger));
        return true;
    }

    /// <summary>
    /// Traitement unique de l'issue d'un paiement en ligne (notification ou rapprochement) : montant comparé, état
    /// relu sous verrou, appliqué une seule fois. Un paiement échoué ou abandonné, finalement encaissé, est crédité.
    /// Renvoie vrai si le paiement a changé.
    /// </summary>
    private async Task<bool> SettleAsync(PrepaFeePayment payment, ProviderAnswer answer)
    {
        if (answer.State is ProviderState.Silent or ProviderState.Pending) return false;
        string? mismatch = null;
        var late = false;
        var changed = await ModulePayments.LockedAsync(_db, _wallet, payment.Id, async () =>
        {
            await _db.Entry(payment).ReloadAsync();
            late = payment.Status == PrepaFeePayment.Failed;
            if (payment.Status != PrepaFeePayment.Pending && !(late && answer.State == ProviderState.Completed)) return false;
            mismatch = ModulePayments.Mismatch(payment.AmountXaf, answer);
            if (mismatch != null) return false;
            payment.Status = answer.State == ProviderState.Completed ? PrepaFeePayment.Paid : PrepaFeePayment.Failed;
            if (payment.Status == PrepaFeePayment.Paid)
            {
                payment.PaidAt = DateTime.UtcNow;
                payment.NotchpayReference ??= answer.Transaction.Reference;
            }
            await _db.SaveChangesAsync();
            return true;
        });
        if (mismatch != null)
            await ModulePayments.AlertOnceAsync(_db, _ntfy, _logger, $"ecart:PFEE:{payment.Id}", "Écart de montant sur un paiement de frais de prépa",
                $"Paiement de frais #{payment.Id}, élève #{payment.StudentId}, établissement #{payment.InstitutionId}, réf. {payment.NotchpayReference} : {mismatch}. Rien n'a été crédité, vérification manuelle requise.");
        if (!changed || payment.Status != PrepaFeePayment.Paid) return changed;

        await CreditAsync(payment);
        if (late) await AlertOverpaidAsync(payment);
        await NotifyPaidAsync(payment);
        return true;
    }

    /// <summary>
    /// Confirmation tardive d'un paiement que le candidat avait déjà remplacé : l'argent encaissé revient à
    /// l'établissement, qui rembourse par le bouton habituel ; l'administrateur est prévenu.
    /// </summary>
    private async Task AlertOverpaidAsync(PrepaFeePayment payment)
    {
        var total = await _db.PrepaFeeSchedules.AsNoTracking().Where(s => s.Id == payment.ScheduleId).SelectMany(s => s.Installments).SumAsync(i => i.AmountXaf);
        var (paid, _) = await TotalsAsync(_db, payment.ScheduleId, payment.StudentId);
        if (paid <= total) return;
        await ModulePayments.AlertOnceAsync(_db, _ntfy, _logger, $"depassement:PFEE:{payment.Id}", "Frais de prépa payés plus que le total dû",
            $"Paiement de frais #{payment.Id} confirmé tardivement (réf. {payment.NotchpayReference}) : l'élève #{payment.StudentId} a payé {paid:0} XAF pour {total:0} XAF dus. " +
            $"Montant crédité à l'établissement #{payment.InstitutionId}, qui peut rembourser le trop-perçu.");
    }

    private async Task NotifyPaidAsync(PrepaFeePayment payment)
    {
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
        var recent = now.AddMinutes(-10);
        var lateSince = now - ModulePayments.LateCheckWindow;
        var ids = await _db.PrepaFeePayments.AsNoTracking()
            .Where(p => p.Method == PrepaFeePayment.Online
                && ((p.Status == PrepaFeePayment.Pending && p.CreatedAt < recent)
                    || (p.Status == PrepaFeePayment.Failed && p.NotchpayReference != null && p.CreatedAt >= lateSince)))
            .OrderByDescending(p => p.Status == PrepaFeePayment.Pending).ThenBy(p => p.Id).Take(ModulePayments.BatchSize)
            .Select(p => p.Id).ToListAsync();
        var done = 0;
        foreach (var id in ids)
        {
            try { if (await ReconcileOneAsync(id, now)) done++; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Rapprochement des frais {PaymentId} en échec", id);
                _db.ChangeTracker.Clear();
            }
        }
        // Rattrapage d'un crédit manqué (erreur passagère au moment de la confirmation).
        var paid = await _db.PrepaFeePayments.AsNoTracking()
            .Where(p => p.Method == PrepaFeePayment.Online && (p.Status == PrepaFeePayment.Paid || p.Status == PrepaFeePayment.Refunded) && p.PaidAt > now.AddDays(-7))
            .ToListAsync();
        foreach (var p in paid)
            if (await _wallet.FindByKeyAsync(RevenueKey(p.Id)) == null) await CreditAsync(p);
        return done;
    }

    private async Task<bool> ReconcileOneAsync(int id, DateTime now)
    {
        var p = await _db.PrepaFeePayments.FirstOrDefaultAsync(x => x.Id == id);
        if (p == null) return false;
        var answer = p.NotchpayReference is { Length: > 0 } reference
            ? await ModulePayments.AskAsync(_notchPay, reference, _logger)
            : new ProviderAnswer(ProviderState.Pending, new NotchPayWebhookTransaction());
        if (await SettleAsync(p, answer)) return true;
        if (p.Status != PrepaFeePayment.Pending || !ModulePayments.IsAbandoned(p.CreatedAt, now, answer.State)) return false;

        if (!await SettleAsync(p, new ProviderAnswer(ProviderState.Failed, answer.Transaction))) return false;
        if (answer.State == ProviderState.Silent)
            await ModulePayments.AlertOnceAsync(_db, _ntfy, _logger, $"silence:PFEE:{p.Id}", "Paiement de frais de prépa non vérifié chez NotchPay",
                $"Paiement de frais #{p.Id}, élève #{p.StudentId}, {p.AmountXaf:0} XAF, réf. {p.NotchpayReference} : NotchPay ne répond pas depuis plus de 24 heures, le paiement est classé en échec. Vérifier à la main s'il a été encaissé.");
        return true;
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
