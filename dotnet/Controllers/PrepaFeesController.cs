using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// Prépa, lot 3 étape 12 : frais de session (décisions de Georges du 07/12/2026).
///
/// Établissement :
/// GET    /api/institution/prepa-fees                         sessions, échéanciers, état de chaque candidat, frais retirables
/// PUT    /api/institution/prepa-fees/{groupId}/schedule      fixer les tranches (liste vide = plus de frais, sans paiement)
/// POST   /api/institution/prepa-fees/{groupId}/payments      noter un paiement hors ligne (espèces, Mobile Money direct, autre)
/// DELETE /api/institution/prepa-fees/payments/{id}           retirer un paiement noté par erreur (hors ligne seulement)
/// POST   /api/institution/prepa-fees/payments/{id}/refund    rembourser un paiement en ligne (vers le numéro qui a payé)
/// POST   /api/institution/prepa-fees/payout                  retirer des frais encaissés vers Mobile Money
///
/// Candidat ou parent :
/// GET    /api/institution/prepa-fees/mine?childId=           frais de mes sessions (ou de celles de l'enfant)
/// POST   /api/institution/prepa-fees/pay                     payer en Mobile Money (crédité à l'établissement, 0 % de commission)
///
/// Seuls les frais encaissés en ligne, moins les sorties déjà faites, peuvent quitter le portefeuille de
/// l'établissement (<see cref="PrepaFeeLedger"/>) ; crédits et licences restent non retirables.
/// </summary>
[ApiController]
[Route("api/institution/prepa-fees")]
[Authorize]
public class PrepaFeesController : ControllerBase
{
    public const int MaxTranches = 12;
    public const decimal MaxTrancheXaf = 10_000_000m;

    private readonly ApplicationDbContext _db;
    private readonly IPrepaFeeService _fees;
    private readonly IWalletService _wallet;

    public PrepaFeesController(ApplicationDbContext db, IPrepaFeeService fees, IWalletService wallet)
    {
        _db = db;
        _fees = fees;
        _wallet = wallet;
    }

    public record TrancheInput(string? Label, decimal AmountXaf, DateTime DueDate);
    public record ScheduleRequest(List<TrancheInput>? Installments);
    public record OfflinePaymentRequest(int StudentId, decimal AmountXaf, string? Method, string? Note, DateTime? PaidAt);
    public record RefundRequest(string? Reason);
    public record PayoutRequest(string? Operator, string? Phone, decimal AmountXaf, string? ClientRequestId);
    public record PayRequest(string? GroupId, string? ChildId, decimal AmountXaf, string? Phone);

    private async Task<int?> MyInstitutionIdAsync(int userId) =>
        await _db.Users.Where(u => u.Id == userId).Select(u => u.InstitutionId).FirstOrDefaultAsync();

    private IActionResult Fail(PrepaFeeException ex) => StatusCode(ex.HttpStatus, new { error = ex.Message });

    private static List<PrepaFeeMath.Tranche> TranchesOf(PrepaFeeSchedule s) =>
        s.Installments.Select(i => new PrepaFeeMath.Tranche(i.Id, i.Label, i.AmountXaf, i.DueDate)).ToList();

    private static object StatusDto(PrepaFeeMath.Status st) => new
    {
        totalXaf = st.TotalXaf, paidXaf = st.PaidXaf, remainingXaf = st.RemainingXaf, overdueXaf = st.OverdueXaf,
        tranches = st.Tranches.Select(t => new { t.Id, t.Label, t.AmountXaf, t.DueDate, coveredXaf = t.CoveredXaf, t.Paid, t.Late }),
        next = st.Next == null ? null : new { st.Next.Id, st.Next.Label, st.Next.AmountXaf, st.Next.DueDate, coveredXaf = st.Next.CoveredXaf, st.Next.Late },
    };

    private static object PaymentDto(PrepaFeePayment p, Withdrawal? refund) => new
    {
        id = p.PublicId, p.StudentId, p.AmountXaf, p.Method, p.Status, p.Note, p.PaidAt, p.CreatedAt, p.RefundedAt, p.RefundReason,
        byParent = p.PayerUserId != null && p.PayerUserId != p.StudentId,
        refundStatus = refund?.Status,
    };

    // ----- Établissement -----

    [HttpGet]
    public async Task<IActionResult> Overview()
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var me = User.GetUserId();
        var institutionId = await MyInstitutionIdAsync(me);
        if (institutionId is not int iid)
            return Ok(new { data = new { sessions = Array.Empty<object>(), withdrawableXaf = 0m, walletAvailableXaf = 0m, payouts = Array.Empty<object>() }, success = true });

        var groups = await _db.StudyGroups.AsNoTracking().Where(g => g.OwnerId == me && g.IsActive)
            .OrderBy(g => g.ExamDate).ThenBy(g => g.Name)
            .Select(g => new { g.Id, g.PublicId, g.Name, g.ExamDate }).ToListAsync();
        var groupIds = groups.Select(g => g.Id).ToList();
        var schedules = await _db.PrepaFeeSchedules.AsNoTracking().Include(s => s.Installments)
            .Where(s => groupIds.Contains(s.GroupId)).ToDictionaryAsync(s => s.GroupId);
        var members = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => groupIds.Contains(m.StudyGroupId) && m.Role != InstitutionTeachersController.TeacherRole)
            .Select(m => new { m.StudyGroupId, m.UserId, m.User!.FirstName, m.User.LastName }).ToListAsync();
        var payments = await _db.PrepaFeePayments.AsNoTracking()
            .Where(p => p.InstitutionId == iid && groupIds.Contains(p.GroupId) && p.Status != PrepaFeePayment.Failed)
            .OrderBy(p => p.CreatedAt).ToListAsync();
        var refundIds = payments.Where(p => p.RefundWithdrawalId != null).Select(p => p.RefundWithdrawalId!.Value).ToList();
        var refunds = await _db.Withdrawals.AsNoTracking().Where(w => refundIds.Contains(w.Id)).ToDictionaryAsync(w => w.Id);
        var today = DateTime.UtcNow;

        var sessions = groups.Select(g =>
        {
            var s = schedules.GetValueOrDefault(g.Id);
            var tranches = s == null ? new List<PrepaFeeMath.Tranche>() : PrepaFeeMath.Ordered(TranchesOf(s));
            var candidates = members.Where(m => m.StudyGroupId == g.Id).OrderBy(m => m.LastName).ThenBy(m => m.FirstName).Select(m =>
            {
                var mine = payments.Where(p => p.GroupId == g.Id && p.StudentId == m.UserId).ToList();
                var st = PrepaFeeMath.Compute(tranches, mine.Where(p => p.Status == PrepaFeePayment.Paid).Sum(p => p.AmountXaf), today);
                return new
                {
                    studentId = m.UserId,
                    name = $"{m.FirstName} {m.LastName}".Trim(),
                    status = st,
                    pendingXaf = mine.Where(p => p.Status == PrepaFeePayment.Pending).Sum(p => p.AmountXaf),
                    payments = mine.Select(p => PaymentDto(p, p.RefundWithdrawalId is int w ? refunds.GetValueOrDefault(w) : null)).ToList(),
                };
            }).ToList();
            return new
            {
                g.Id, g.PublicId, g.Name, g.ExamDate,
                installments = tranches.Select(t => new { t.Id, t.Label, t.AmountXaf, t.DueDate }),
                totals = new
                {
                    expectedXaf = candidates.Sum(c => c.status.TotalXaf),
                    paidXaf = candidates.Sum(c => c.status.PaidXaf),
                    remainingXaf = candidates.Sum(c => c.status.RemainingXaf),
                    overdueXaf = candidates.Sum(c => c.status.OverdueXaf),
                    lateCandidates = candidates.Count(c => c.status.OverdueXaf > 0),
                },
                candidates = candidates.Select(c => new { c.studentId, c.name, status = StatusDto(c.status), c.pendingXaf, c.payments }),
            };
        }).ToList();

        var holder = await InstitutionWallet.ResolveHolderAsync(_db, iid, me);
        var payouts = await _db.PrepaFeePayouts.AsNoTracking().Where(p => p.InstitutionId == iid)
            .Join(_db.Withdrawals.AsNoTracking(), p => p.WithdrawalId, w => w.Id,
                (p, w) => new { p.Kind, p.AmountXaf, p.CreatedAt, w.Status, w.Operator, w.Phone, w.FailureReason })
            .OrderByDescending(x => x.CreatedAt).Take(50).ToListAsync();

        return Ok(new
        {
            data = new
            {
                sessions,
                withdrawableXaf = await PrepaFeeLedger.AvailableAsync(_db, iid),
                walletAvailableXaf = await _wallet.GetAvailableAsync(holder),
                minimumPayoutXaf = WithdrawalService.MinimumXaf,
                payouts = payouts.Select(p => new
                {
                    p.Kind, p.AmountXaf, p.CreatedAt, p.Status, p.Operator,
                    phone = p.Phone.Length > 4 ? $"…{p.Phone[^4..]}" : p.Phone,
                    p.FailureReason,
                }),
            },
            success = true,
        });
    }

    private async Task<(int InstitutionId, StudyGroup Group)?> MyGroupAsync(string groupRef)
    {
        var me = User.GetUserId();
        if (await MyInstitutionIdAsync(me) is not int iid) return null;
        if (await HttpContext.ResolveRefAsync(groupRef, db => db.StudyGroups) is not { } groupId) return null;
        var group = await _db.StudyGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == groupId && g.OwnerId == me && g.IsActive);
        return group == null ? null : (iid, group);
    }

    [HttpPut("{groupId:entityref}/schedule")]
    public async Task<IActionResult> SetSchedule([FromRoute(Name = "groupId")] string groupRef, [FromBody] ScheduleRequest req)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        if (await MyGroupAsync(groupRef) is not { } found) return NotFound(new { error = "Session introuvable." });
        var (iid, group) = found;

        var input = req.Installments ?? new();
        if (input.Count > MaxTranches) return BadRequest(new { error = $"{MaxTranches} tranches au plus." });
        foreach (var t in input)
        {
            var label = (t.Label ?? "").Trim();
            if (label.Length == 0 || label.Length > 100) return BadRequest(new { error = "Chaque tranche a un libellé (100 caractères au plus)." });
            if (t.AmountXaf <= 0 || t.AmountXaf != decimal.Truncate(t.AmountXaf) || t.AmountXaf > MaxTrancheXaf)
                return BadRequest(new { error = "Chaque tranche a un montant entier en FCFA, de 1 à 10 000 000." });
            if (t.DueDate == default) return BadRequest(new { error = "Chaque tranche a une date limite." });
        }

        var schedule = await _db.PrepaFeeSchedules.Include(s => s.Installments).FirstOrDefaultAsync(s => s.GroupId == group.Id);
        if (input.Count == 0)
        {
            if (schedule == null) return Ok(new { success = true });
            if (await _db.PrepaFeePayments.AnyAsync(p => p.ScheduleId == schedule.Id && p.Status != PrepaFeePayment.Failed))
                return Conflict(new { error = "Des paiements existent déjà : modifiez les tranches au lieu de supprimer les frais." });
            _db.PrepaFeeSchedules.Remove(schedule);
            await _db.SaveChangesAsync();
            return Ok(new { success = true });
        }

        if (schedule == null)
        {
            schedule = new PrepaFeeSchedule { InstitutionId = iid, GroupId = group.Id };
            _db.PrepaFeeSchedules.Add(schedule);
        }
        // Mise à jour en place, rang par rang : une tranche gardée garde son identifiant (et ses rappels déjà envoyés).
        var existing = schedule.Installments.OrderBy(i => i.SortOrder).ThenBy(i => i.Id).ToList();
        var ordered = input.OrderBy(t => t.DueDate.Date).ToList();
        for (var k = 0; k < ordered.Count; k++)
        {
            var row = k < existing.Count ? existing[k] : null;
            if (row == null)
            {
                row = new PrepaFeeInstallment();
                schedule.Installments.Add(row);
            }
            row.Label = ordered[k].Label!.Trim();
            row.AmountXaf = ordered[k].AmountXaf;
            row.DueDate = DateTime.SpecifyKind(ordered[k].DueDate.Date, DateTimeKind.Utc);
            row.SortOrder = k;
        }
        foreach (var extra in existing.Skip(ordered.Count)) _db.PrepaFeeInstallments.Remove(extra);
        schedule.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { success = true, totalXaf = ordered.Sum(t => t.AmountXaf) });
    }

    [HttpPost("{groupId:entityref}/payments")]
    public async Task<IActionResult> RecordOffline([FromRoute(Name = "groupId")] string groupRef, [FromBody] OfflinePaymentRequest req)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        if (await MyGroupAsync(groupRef) is not { } found) return NotFound(new { error = "Session introuvable." });
        var (iid, group) = found;
        var schedule = await _db.PrepaFeeSchedules.AsNoTracking().Include(s => s.Installments).FirstOrDefaultAsync(s => s.GroupId == group.Id);
        if (schedule == null) return BadRequest(new { error = "Fixez d'abord les frais de la session." });
        var candidate = await _db.StudyGroupMembers.AsNoTracking()
            .AnyAsync(m => m.StudyGroupId == group.Id && m.UserId == req.StudentId && m.Role != InstitutionTeachersController.TeacherRole);
        if (!candidate) return NotFound(new { error = "Candidat introuvable." });
        var method = (req.Method ?? "").Trim().ToLowerInvariant();
        if (!PrepaFeePayment.OfflineMethods.Contains(method)) return BadRequest(new { error = "Mode de paiement inconnu." });
        if (req.AmountXaf <= 0 || req.AmountXaf != decimal.Truncate(req.AmountXaf)) return BadRequest(new { error = "Le montant doit être un nombre entier de FCFA." });
        var (paid, pending) = await PrepaFeeService.TotalsAsync(_db, schedule.Id, req.StudentId);
        var remaining = schedule.Installments.Sum(i => i.AmountXaf) - paid - pending;
        if (req.AmountXaf > remaining) return BadRequest(new { error = $"Le montant dépasse le reste à payer ({Math.Max(0, remaining):0} FCFA)." });
        var note = (req.Note ?? "").Trim();
        if (note.Length > 300) return BadRequest(new { error = "Note trop longue (300 caractères au plus)." });
        var paidAt = req.PaidAt is DateTime d && d <= DateTime.UtcNow.AddDays(1) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : DateTime.UtcNow;

        var payment = new PrepaFeePayment
        {
            InstitutionId = iid, ScheduleId = schedule.Id, GroupId = group.Id, StudentId = req.StudentId,
            AmountXaf = req.AmountXaf, Method = method, Status = PrepaFeePayment.Paid, PaidAt = paidAt,
            Note = note.Length == 0 ? null : note, RecordedByUserId = User.GetUserId(),
        };
        _db.PrepaFeePayments.Add(payment);
        await _db.SaveChangesAsync();
        return Ok(new { success = true, data = PaymentDto(payment, null) });
    }

    private async Task<int?> MyPaymentIdAsync(string paymentRef)
    {
        if (await MyInstitutionIdAsync(User.GetUserId()) is not int iid) return null;
        if (await HttpContext.ResolveRefAsync(paymentRef, db => db.PrepaFeePayments) is not { } id) return null;
        return await _db.PrepaFeePayments.AnyAsync(p => p.Id == id && p.InstitutionId == iid) ? id : null;
    }

    [HttpDelete("payments/{id:entityref}")]
    public async Task<IActionResult> DeleteOffline([FromRoute(Name = "id")] string paymentRef)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        if (await MyPaymentIdAsync(paymentRef) is not int id) return NotFound(new { error = "Paiement introuvable." });
        var payment = await _db.PrepaFeePayments.FirstAsync(p => p.Id == id);
        if (payment.Method == PrepaFeePayment.Online) return BadRequest(new { error = "Un paiement en ligne ne se retire pas : remboursez-le." });
        _db.PrepaFeePayments.Remove(payment);
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }

    [HttpPost("payments/{id:entityref}/refund")]
    public async Task<IActionResult> Refund([FromRoute(Name = "id")] string paymentRef, [FromBody] RefundRequest req)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        if (await MyPaymentIdAsync(paymentRef) is not int id) return NotFound(new { error = "Paiement introuvable." });
        try
        {
            var p = await _fees.RefundAsync(User.GetUserId(), id, req.Reason);
            var w = p.RefundWithdrawalId is int wid ? await _db.Withdrawals.AsNoTracking().FirstOrDefaultAsync(x => x.Id == wid) : null;
            return Ok(new { success = true, data = PaymentDto(p, w) });
        }
        catch (PrepaFeeException ex) { return Fail(ex); }
    }

    [HttpPost("payout")]
    public async Task<IActionResult> Payout([FromBody] PayoutRequest req)
    {
        if (User.GetUserRole() != "institution") return Forbid();
        try
        {
            var w = await _fees.PayoutAsync(User.GetUserId(), req.Operator, req.Phone, req.AmountXaf, req.ClientRequestId);
            return Ok(new { success = true, data = new { w.AmountXaf, w.Status, w.Operator, w.RequestedAt } });
        }
        catch (PrepaFeeException ex) { return Fail(ex); }
    }

    // ----- Candidat ou parent -----

    [HttpGet("mine")]
    public async Task<IActionResult> Mine([FromQuery] string? childId = null)
    {
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), User.GetUserRole(), childId) is not { } me)
            return NotFound(new { error = "Enfant introuvable." });
        var groups = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.UserId == me && m.Role != InstitutionTeachersController.TeacherRole && m.StudyGroup != null && m.StudyGroup.IsActive)
            .Select(m => new { m.StudyGroup!.Id, m.StudyGroup.PublicId, m.StudyGroup.Name, m.StudyGroup.OwnerId }).ToListAsync();
        var groupIds = groups.Select(g => g.Id).ToList();
        var schedules = await _db.PrepaFeeSchedules.AsNoTracking().Include(s => s.Installments)
            .Where(s => groupIds.Contains(s.GroupId)).ToListAsync();
        if (schedules.Count == 0) return Ok(new { data = Array.Empty<object>(), success = true });
        var institutionIds = schedules.Select(s => s.InstitutionId).Distinct().ToList();
        var institutions = await _db.Institutions.AsNoTracking().Where(i => institutionIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Name);
        var payments = await _db.PrepaFeePayments.AsNoTracking()
            .Where(p => p.StudentId == me && groupIds.Contains(p.GroupId) && p.Status != PrepaFeePayment.Failed)
            .OrderBy(p => p.CreatedAt).ToListAsync();
        var today = DateTime.UtcNow;

        var data = schedules.Select(s =>
        {
            var g = groups.First(x => x.Id == s.GroupId);
            var mine = payments.Where(p => p.ScheduleId == s.Id).ToList();
            var st = PrepaFeeMath.Compute(TranchesOf(s), mine.Where(p => p.Status == PrepaFeePayment.Paid).Sum(p => p.AmountXaf), today);
            return new
            {
                groupId = g.PublicId, groupName = g.Name,
                institutionName = institutions.GetValueOrDefault(s.InstitutionId),
                status = StatusDto(st),
                pendingXaf = mine.Where(p => p.Status == PrepaFeePayment.Pending).Sum(p => p.AmountXaf),
                minimumOnlineXaf = PrepaFeeService.MinimumOnlineXaf,
                payments = mine.Select(p => new { id = p.PublicId, p.AmountXaf, p.Method, p.Status, p.PaidAt, p.CreatedAt, p.RefundedAt }),
            };
        }).ToList();
        return Ok(new { data, success = true });
    }

    [HttpPost("pay")]
    public async Task<IActionResult> Pay([FromBody] PayRequest req)
    {
        var role = User.GetUserRole();
        if (role != "student" && role != "parent") return Forbid();
        if (await InstitutionParentNotices.SubjectAsync(_db, HttpContext, User.GetUserId(), role, req.ChildId) is not { } student)
            return NotFound(new { error = "Enfant introuvable." });
        if (string.IsNullOrWhiteSpace(req.GroupId) || await HttpContext.ResolveRefAsync(req.GroupId, db => db.StudyGroups) is not { } groupId)
            return NotFound(new { error = "Session introuvable." });
        try
        {
            var p = await _fees.InitiateOnlineAsync(User.GetUserId(), role, groupId, student, req.AmountXaf, req.Phone);
            return Ok(new { success = true, data = new { id = p.PublicId, p.AmountXaf, p.Status } });
        }
        catch (PrepaFeeException ex) { return Fail(ex); }
    }
}
