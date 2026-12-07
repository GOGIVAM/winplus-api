using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Calculs des frais de session de prépa (lot 3 étape 12), purs et testables : imputation des paiements sur les
/// tranches dans l'ordre des dates, reste dû, retard, prochaine échéance.
/// </summary>
public static class PrepaFeeMath
{
    public sealed record Tranche(int Id, string Label, decimal AmountXaf, DateTime DueDate);

    /// <summary>État d'une tranche pour un candidat : payée, partiellement payée (montant couvert), en retard.</summary>
    public sealed record TrancheState(int Id, string Label, decimal AmountXaf, DateTime DueDate, decimal CoveredXaf, bool Paid, bool Late);

    public sealed record Status(decimal TotalXaf, decimal PaidXaf, decimal RemainingXaf, decimal OverdueXaf,
        IReadOnlyList<TrancheState> Tranches, TrancheState? Next);

    /// <summary>Tranches dans l'ordre des dates (puis de saisie).</summary>
    public static List<Tranche> Ordered(IEnumerable<Tranche> tranches) => tranches.OrderBy(t => t.DueDate).ThenBy(t => t.Id).ToList();

    /// <param name="paidXaf">Total payé par le candidat (paiements « paid », en ligne ou notés).</param>
    /// <param name="today">Jour courant (UTC) : une tranche dont la date est passée et qui n'est pas couverte est en retard.</param>
    public static Status Compute(IEnumerable<Tranche> tranches, decimal paidXaf, DateTime today)
    {
        var list = Ordered(tranches);
        var left = Math.Max(0, paidXaf);
        var states = new List<TrancheState>();
        foreach (var t in list)
        {
            var covered = Math.Min(left, t.AmountXaf);
            left -= covered;
            var paid = covered >= t.AmountXaf;
            states.Add(new TrancheState(t.Id, t.Label, t.AmountXaf, t.DueDate, covered, paid, !paid && t.DueDate.Date < today.Date));
        }
        var total = list.Sum(t => t.AmountXaf);
        var overdue = states.Where(s => s.Late).Sum(s => s.AmountXaf - s.CoveredXaf);
        return new Status(total, Math.Max(0, paidXaf), Math.Max(0, total - paidXaf), overdue, states, states.FirstOrDefault(s => !s.Paid));
    }
}

/// <summary>
/// Frais encaissés qui peuvent encore sortir du portefeuille d'un établissement (règle 17.14 assouplie le
/// 07/12/2026) : paiements en ligne confirmés (y compris ceux remboursés depuis), moins les sorties déjà faites
/// (retraits et remboursements), sauf celles dont le transfert a échoué ou a été annulé (fonds restitués).
/// </summary>
public static class PrepaFeeLedger
{
    public static async Task<decimal> CollectedOnlineAsync(ApplicationDbContext db, int institutionId) =>
        await db.PrepaFeePayments.AsNoTracking()
            .Where(p => p.InstitutionId == institutionId && p.Method == PrepaFeePayment.Online
                && (p.Status == PrepaFeePayment.Paid || p.Status == PrepaFeePayment.Refunded))
            .SumAsync(p => (decimal?)p.AmountXaf) ?? 0m;

    public static async Task<decimal> OutflowsAsync(ApplicationDbContext db, int institutionId)
    {
        var rows = await db.PrepaFeePayouts.AsNoTracking().Where(p => p.InstitutionId == institutionId)
            .Join(db.Withdrawals.AsNoTracking(), p => p.WithdrawalId, w => w.Id, (p, w) => new { p.AmountXaf, w.Status })
            .ToListAsync();
        return rows.Where(r => r.Status != WithdrawalStatus.Failed && r.Status != WithdrawalStatus.Cancelled).Sum(r => r.AmountXaf);
    }

    public static async Task<decimal> AvailableAsync(ApplicationDbContext db, int institutionId) =>
        Math.Max(0, await CollectedOnlineAsync(db, institutionId) - await OutflowsAsync(db, institutionId));

    /// <summary>Sortie de frais rejouée par un administrateur (WithdrawalService.RetryAsync) : la nouvelle demande garde le même lien.</summary>
    public static async Task<PrepaFeePayout?> OfWithdrawalAsync(ApplicationDbContext db, int withdrawalId) =>
        await db.PrepaFeePayouts.AsNoTracking().FirstOrDefaultAsync(p => p.WithdrawalId == withdrawalId);

    public static async Task LinkAsync(ApplicationDbContext db, Withdrawal w, PrepaFeePayout template)
    {
        db.PrepaFeePayouts.Add(new PrepaFeePayout
        {
            InstitutionId = template.InstitutionId, WithdrawalId = w.Id, Kind = template.Kind, PaymentId = template.PaymentId,
            AmountXaf = w.AmountXaf, RequestedByUserId = template.RequestedByUserId,
        });
        if (template.Kind == PrepaFeePayout.KindRefund && template.PaymentId is int pid)
        {
            var payment = await db.PrepaFeePayments.FirstOrDefaultAsync(p => p.Id == pid);
            if (payment != null)
            {
                payment.RefundWithdrawalId = w.Id;
                payment.Status = PrepaFeePayment.Refunded;
                payment.RefundedAt ??= DateTime.UtcNow;
            }
        }
        await db.SaveChangesAsync();
    }
}
