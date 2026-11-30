using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Services;

using Backend.Utils;

namespace Backend.Controllers;

/// <summary>
/// Décision 10.10 du suivi : écran admin minimal pour les demandes de
/// remboursement. Une commande passée en <c>refund_requested</c>
/// (<c>POST /orders/{id}/refund</c>) ne pouvait plus être annulée ni repayée
/// (décisions 10.3, 10.5, 10.6, <see cref="OrderStatusRules"/>), mais aucun
/// chemin ne permettait à un administrateur de l'en sortir.
///
/// Volontairement borné : pas de remboursement partiel, pas de motif
/// structuré, pas de virement Mobile Money.
///
/// GET  /api/admin/refunds                 commandes en refund_requested
/// POST /api/admin/refunds/{orderId}/approve refund_requested → refunded
/// POST /api/admin/refunds/{orderId}/reject  refund_requested → completed
///
/// L'accès au contenu catalogue et le revenu dérivent du statut de la
/// commande via <see cref="PaidOrderStatus"/> (ContentAccessService,
/// LibraryController, CourseEnrollmentController, TeacherService…).
/// <c>refunded</c> n'étant pas un statut payé, l'approbation les retire
/// exactement comme pour une commande <c>failed</c>/<c>cancelled</c> ; le rejet
/// remet <c>completed</c>, qui conserve les deux.
///
/// Décision 10.11 : les droits matérialisés hors de la commande (abonnement,
/// inscription à une formation, assignation de classe) ne relisent pas ce
/// statut ; l'approbation les retire explicitement (voir
/// <c>RevokeLinkedAccessAsync</c>).
/// </summary>
[ApiController]
[Route("api/admin/refunds")]
[Authorize(Policy = "AdminOnly")]
public class AdminRefundsController : ControllerBase
{
    /// <summary>Statut d'une demande en attente, tel qu'écrit par OrdersController.RequestRefund.</summary>
    private const string RefundRequestedStatus = "refund_requested";

    /// <summary>
    /// Statut « remboursée ». Valeur déjà prévue par le modèle
    /// (commentaire de <c>Order.Status</c> : Pending, Completed, Failed,
    /// Refunded), écrite en minuscules selon la convention du Module 19, et
    /// déjà reconnue par l'écran admin des utilisateurs et par les
    /// paiements (<c>Payment.Status = "refunded"</c>).
    /// </summary>
    private const string RefundedStatus = "refunded";

    private const string CompletedStatus = "completed";

    private readonly ApplicationDbContext _db;
    private readonly INtfyService _ntfy;
    private readonly IContentAccessService _contentAccess;
    private readonly ILogger<AdminRefundsController> _logger;
    private readonly IWalletService _wallet;
    private readonly ICatalogRefundService _catalogRefunds;
    private readonly IAdminAuditService _audit;

    public AdminRefundsController(
        ApplicationDbContext db,
        INtfyService ntfy,
        IContentAccessService contentAccess,
        ILogger<AdminRefundsController> logger,
        IWalletService wallet,
        ICatalogRefundService catalogRefunds,
        IAdminAuditService audit)
    {
        _catalogRefunds = catalogRefunds;
        _audit = audit;
        _wallet = wallet;
        _db = db;
        _ntfy = ntfy;
        _contentAccess = contentAccess;
        _logger = logger;
    }

    /// <summary>
    /// Bilan de ce que l'approbation a réellement retiré (décision 10.11),
    /// renvoyé à l'écran admin. <c>Warnings</c> liste les liens que la base ne
    /// permet pas d'établir sans ambiguïté : l'administrateur doit alors
    /// vérifier à la main, plutôt que de croire l'accès retiré.
    /// </summary>
    private sealed record RevocationResult(
        int Subscriptions,
        int SubscriptionCourseEnrollments,
        int PurchasedCourseEnrollments,
        int ClassAssignments,
        List<string> Warnings)
    {
        public static RevocationResult None() => new(0, 0, 0, 0, new List<string>());
    }

    /// <summary>
    /// Commandes en attente de décision, les plus anciennes demandes d'abord.
    /// <c>requestedAt</c> est <c>Order.UpdatedAt</c>, posé par
    /// RequestRefund au moment de la demande (aucune autre écriture ne touche
    /// une commande <c>refund_requested</c> depuis la passe 10.1-10.9).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetPending()
    {
        try
        {
            var rows = await _db.Orders.AsNoTracking()
                .Where(o => o.Status.ToLower() == RefundRequestedStatus)
                .OrderBy(o => o.UpdatedAt ?? o.CreatedAt)
                .Select(o => new
                {
                    id = o.Id,
                    publicId = o.PublicId,
                    orderNumber = o.OrderNumber,
                    totalAmount = o.TotalAmount,
                    paymentMethod = o.PaymentMethod,
                    orderedAt = o.CreatedAt,
                    completedAt = o.CompletedDate,
                    requestedAt = o.UpdatedAt,
                    buyer = o.User == null ? null : new
                    {
                        id = o.User.Id,
                        name = ((o.User.FirstName ?? "") + " " + (o.User.LastName ?? "")).Trim(),
                        email = o.User.Email,
                    },
                    items = o.Items.Select(i => new
                    {
                        subjectId = i.SubjectId,
                        courseId = i.CourseId,
                        title = i.Course != null ? i.Course.Title
                              : i.Subject != null ? i.Subject.Title
                              : null,
                        price = i.PriceAtPurchase,
                    }).ToList(),
                })
                .ToListAsync();

            return Ok(new { data = rows, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la lecture des demandes de remboursement");
            return StatusCode(500, new { success = false, error = "Erreur serveur" });
        }
    }

    /// <summary>
    /// Approuve : la commande passe en <c>refunded</c>. Accès catalogue et
    /// revenu du vendeur tombent d'eux-mêmes (statut hors
    /// <see cref="PaidOrderStatus"/>) ; abonnement, inscriptions de formation
    /// et assignations de classe liés sont retirés explicitement (10.11).
    /// Une commission d'affiliation encore <c>pending</c> sur cette commande
    /// est annulée (<c>reversed</c>), comme le fait déjà
    /// AffiliateCommissionMaturityService pour une commande annulée ou échouée.
    /// Aucun argent n'est renvoyé vers Mobile Money.
    /// </summary>
    [HttpPost("{orderId:entityref}/approve")]
    public async Task<IActionResult> Approve([FromRoute(Name = "orderId")] string orderIdRef, [FromBody] AdminRefundDecisionRequest? request = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(orderIdRef, out var reference)
            || await _db.Orders.ResolveIdAsync(reference) is not { } orderId)
            return NotFound();
        return await DecideAsync(orderId, approve: true, request?.Reason);
    }

    /// <summary>
    /// Rejette : la commande revient en <c>completed</c>, accès et revenu
    /// restent acquis comme avant la demande.
    /// </summary>
    [HttpPost("{orderId:entityref}/reject")]
    public async Task<IActionResult> Reject([FromRoute(Name = "orderId")] string orderIdRef, [FromBody] AdminRefundDecisionRequest? request = null)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(orderIdRef, out var reference)
            || await _db.Orders.ResolveIdAsync(reference) is not { } orderId)
            return NotFound();
        return await DecideAsync(orderId, approve: false, request?.Reason);
    }

    /// <summary>
    /// Lot 9.7a (18.5) : montant qui sera crédité au portefeuille de
    /// l'acheteur si la demande est approuvée (affiché avant de décider).
    /// </summary>
    [HttpGet("{orderId:entityref}/preview")]
    public async Task<IActionResult> Preview([FromRoute(Name = "orderId")] string orderIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(orderIdRef, out var reference)
            || await _db.Orders.ResolveIdAsync(reference) is not { } orderId)
            return NotFound();
        var decision = await _catalogRefunds.PreviewAsync(orderId);
        return Ok(new
        {
            success = true,
            data = decision == null ? null : new
            {
                refundXaf = decision.RefundXaf,
                feeXaf = decision.FeeXaf,
                balancePartXaf = decision.BalancePartXaf,
                paymentKind = decision.PaymentKind,
            },
        });
    }

    /// <summary>
    /// Lot 9.7a : historique des demandes traitées (journal d'audit), avec le
    /// crédit réellement décidé. Paginé, plus récentes d'abord.
    /// </summary>
    [HttpGet("history")]
    public async Task<IActionResult> History([FromQuery] int page = 1, [FromQuery] int pageSize = 25)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = _db.AdminAuditLogs.AsNoTracking()
            .Where(a => a.Action == Backend.Models.Entities.AdminAuditActions.RefundApproved
                     || a.Action == Backend.Models.Entities.AdminAuditActions.RefundRejected);
        var total = await query.CountAsync();
        var rows = await query.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var orderIds = rows.Select(r => int.TryParse(r.TargetId, out var id) ? id : 0).Where(id => id > 0).Distinct().ToList();
        var decisions = await _db.CatalogRefundDecisions.AsNoTracking()
            .Where(d => orderIds.Contains(d.OrderId)).ToDictionaryAsync(d => d.OrderId);
        var items = rows.Select(r =>
        {
            int.TryParse(r.TargetId, out var oid);
            decisions.TryGetValue(oid, out var d);
            return new
            {
                id = r.Id,
                orderId = oid,
                orderNumber = r.TargetLabel,
                decision = r.Action == Backend.Models.Entities.AdminAuditActions.RefundApproved ? "approved" : "rejected",
                reason = r.Reason,
                decidedBy = r.ActorEmail,
                decidedAt = r.CreatedAt,
                creditedXaf = d?.RefundXaf,
                feeXaf = d?.FeeXaf,
            };
        }).ToList();
        return Ok(new { success = true, data = new { items, total, page, pageSize } });
    }

    private async Task<IActionResult> DecideAsync(int orderId, bool approve, string? reason)
    {
        var targetStatus = approve ? RefundedStatus : CompletedStatus;
        try
        {
            var now = DateTime.UtcNow;
            int reversedCommissions = 0;
            var revocation = RevocationResult.None();
            Backend.Models.Entities.CatalogRefundDecision? credit = null;

            await using (var tx = await _db.Database.BeginTransactionAsync())
            {
                // Mise à jour conditionnelle : seule une commande encore en
                // refund_requested change de statut. Deux décisions
                // concurrentes (double clic, deux administrateurs) ne peuvent
                // donc pas s'appliquer toutes les deux.
                var updated = await _db.Orders
                    .Where(o => o.Id == orderId && o.Status.ToLower() == RefundRequestedStatus)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(o => o.Status, targetStatus)
                        .SetProperty(o => o.UpdatedAt, (DateTime?)now));

                if (updated == 0)
                {
                    var current = await _db.Orders.AsNoTracking()
                        .Where(o => o.Id == orderId)
                        .Select(o => o.Status)
                        .FirstOrDefaultAsync();
                    if (current == null)
                        return NotFound(new { success = false, error = "Commande introuvable" });
                    return Conflict(new
                    {
                        success = false,
                        error = $"Cette commande n'est plus en attente de remboursement (statut actuel : {current}).",
                        status = current,
                    });
                }

                if (approve)
                {
                    reversedCommissions = await _db.AffiliateCommissions
                        .Where(c => c.OrderId == orderId && c.Status == "pending")
                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, "reversed"));

                    // Décision 10.11 : le statut suffit pour le contenu
                    // catalogue acheté, pas pour les droits matérialisés
                    // ailleurs (abonnement, inscription à une formation,
                    // assignation de classe), qui ne relisent pas la commande.
                    // Même transaction : la décision et le retrait d'accès
                    // s'appliquent ensemble ou pas du tout.
                    revocation = await RevokeLinkedAccessAsync(orderId, now);

                    // Lot 9.7a (18.5) : crédit au portefeuille de l'acheteur,
                    // figé dans la même transaction que la décision.
                    credit = await _catalogRefunds.DecideAsync(orderId, User.GetUserId());
                }

                await tx.CommitAsync();
            }

            // Les droits sont gardés 60 s en mémoire (EntitlementService) : sans cette invalidation, un abonnement
            // remboursé restait affiché et utilisable jusqu'à l'expiration du cache (constaté le 30/11/2026, alors
            // que la souscription, elle, invalide aussitôt).
            if (approve) Backend.Services.Entitlements.EntitlementService.InvalidateAll();

            // Lot 2, Module 1 : l'approbation se traduit dans le journal par
            // des contre-passations (vente de l'auteur retirée, débit du
            // paiement par solde restitué, commission d'affiliation annulée),
            // jamais par une suppression d'écriture. Idempotent ; rattrapé par
            // la réconciliation en cas d'échec.
            if (approve)
            {
                try
                {
                    await _wallet.SyncOrderAsync(orderId);
                    var commissionIds = await _db.AffiliateCommissions.AsNoTracking()
                        .Where(c => c.OrderId == orderId).Select(c => c.Id).ToListAsync();
                    foreach (var commissionId in commissionIds)
                        await _wallet.SyncAffiliateCommissionAsync(commissionId);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Contre-passations du remboursement de la commande {OrderId} non posées (réconciliation à venir)", orderId);
                }
            }

            var order = await _db.Orders.AsNoTracking()
                .Where(o => o.Id == orderId)
                .Select(o => new { o.UserId, o.OrderNumber, o.TotalAmount, o.PaymentMethod })
                .FirstAsync();

            _logger.LogInformation(
                "Demande de remboursement de la commande {OrderId} {Decision} par l'administrateur {AdminId} ({Reversed} commission(s) d'affiliation annulée(s), "
                + "{Subs} abonnement(s) résilié(s), {SubCourses} inscription(s) par abonnement et {Courses} inscription(s) achetée(s) désactivée(s), "
                + "{Classes} assignation(s) de classe retirée(s))",
                orderId, approve ? "approuvée" : "rejetée", User.GetUserId(), reversedCommissions,
                revocation.Subscriptions, revocation.SubscriptionCourseEnrollments,
                revocation.PurchasedCourseEnrollments, revocation.ClassAssignments);

            await this.AuditAsync(_audit,
                approve ? Backend.Models.Entities.AdminAuditActions.RefundApproved : Backend.Models.Entities.AdminAuditActions.RefundRejected,
                "Order", orderId, order.OrderNumber,
                new { status = RefundRequestedStatus },
                new { status = targetStatus, creditedXaf = credit?.RefundXaf, feeXaf = credit?.FeeXaf, reversedCommissions },
                reason);

            await NotifyBuyerAsync(orderId, order.UserId, order.OrderNumber, order.TotalAmount, order.PaymentMethod, approve, credit, reason);

            return Ok(new
            {
                data = new
                {
                    id = orderId,
                    status = targetStatus,
                    revoked = new
                    {
                        subscriptions = revocation.Subscriptions,
                        subscriptionCourseEnrollments = revocation.SubscriptionCourseEnrollments,
                        courseEnrollments = revocation.PurchasedCourseEnrollments,
                        classAssignments = revocation.ClassAssignments,
                    },
                    warnings = revocation.Warnings,
                    creditedXaf = credit?.RefundXaf,
                    feeXaf = credit?.FeeXaf,
                },
                success = true,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de la décision sur le remboursement de la commande {OrderId}", orderId);
            return StatusCode(500, new { success = false, error = "Erreur serveur" });
        }
    }

    /// <summary>
    /// Décision 10.11 : retire les droits dérivés de la commande qui ne
    /// relisent pas son statut. Appelée dans la transaction de l'approbation,
    /// après le passage en <c>refunded</c>.
    ///
    /// Aucune de ces tables ne porte de référence de commande exploitable
    /// (Subscriptions n'en a pas ; <c>CourseEnrollment.OrderId</c> est mappé
    /// dans le modèle mais absent du schéma SQL et jamais renseigné ;
    /// TeacherClassContents n'en a pas). Chaque lien est donc reconstitué de
    /// façon stricte, et un droit n'est retiré que s'il ne peut provenir
    /// d'aucune autre commande encore payée : en cas de doute, rien n'est
    /// retiré et un avertissement est remonté à l'administrateur.
    /// </summary>
    private async Task<RevocationResult> RevokeLinkedAccessAsync(int orderId, DateTime now)
    {
        var result = RevocationResult.None();

        var order = await _db.Orders.AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => new { o.UserId, o.Notes, o.CreatedAt })
            .FirstAsync();

        if (order.UserId == null) return result; // commande invité : aucun droit rattaché à un compte
        var userId = order.UserId.Value;

        int subscriptions = 0, subscriptionCourses = 0, purchasedCourses = 0, classAssignments = 0;

        // ── 1. Abonnement ────────────────────────────────────────────────
        // Une commande d'abonnement se reconnaît à son intention dans Notes
        // (SubscriptionOrderIntent) ; l'abonnement créé à sa confirmation se
        // retrouve par le même critère que la garde d'idempotence de
        // SubscriptionActivationService (utilisateur, plan, actif, démarré
        // après la création de la commande).
        if (SubscriptionOrderIntent.TryParse(order.Notes, out var intent))
        {
            var candidates = await _db.Subscriptions
                .Where(s => s.UserId == userId
                         && s.PricingPlanId == intent.PricingPlanId
                         && !s.IsDeleted
                         && s.Status.ToLower() == "active"
                         && s.StartDate >= order.CreatedAt.AddMinutes(-1))
                .OrderBy(s => s.StartDate)
                .ToListAsync();

            if (candidates.Count == 0)
            {
                result.Warnings.Add(
                    "Commande d'abonnement : aucun abonnement actif correspondant n'a été trouvé (déjà expiré, résilié ou jamais activé). Rien à résilier.");
            }
            else
            {
                // Autres commandes payées du même plan, créées après celle-ci :
                // si l'une d'elles précède le démarrage d'un abonnement, c'est
                // peut-être elle qui l'a activé (renouvellement). On ne résilie
                // pas un abonnement qu'une autre commande a pu payer.
                var laterNotes = await _db.Orders.AsNoTracking()
                    .Where(o => o.UserId == userId
                             && o.Id != orderId
                             && o.CreatedAt > order.CreatedAt
                             && o.Notes != null
                             && o.Notes.ToLower().StartsWith("subscription:")
                             && PaidOrderStatus.All.Contains(o.Status.ToLower()))
                    .Select(o => new { o.CreatedAt, o.Notes })
                    .ToListAsync();

                var laterSamePlan = laterNotes
                    .Where(o => SubscriptionOrderIntent.TryParse(o.Notes, out var other)
                             && other.PricingPlanId == intent.PricingPlanId)
                    .Select(o => o.CreatedAt)
                    .ToList();

                foreach (var sub in candidates)
                {
                    if (laterSamePlan.Any(created => created <= sub.StartDate))
                    {
                        result.Warnings.Add(
                            $"Abonnement {sub.Id} non résilié : une autre commande payée du même plan a pu l'activer. À vérifier manuellement.");
                        continue;
                    }
                    SubscriptionTermination.EndNow(sub, now);
                    subscriptions++;
                }

                await _db.SaveChangesAsync();
            }

            // Lot 9.7b (18.16, F6/F7) : les formations ne sont plus jamais
            // incluses dans un abonnement ; les anciennes inscriptions
            // « subscription » sont désactivées ou converties par
            // SQL_CourseSalesTtc97b.sql. Résilier un abonnement ne touche donc
            // plus aux inscriptions de formation (SubscriptionCourseEnrollments
            // reste à 0, champ conservé pour le contrat de réponse).
        }

        // ── 2. Formations achetées dans cette commande ───────────────────
        // Lot 9.7b (F8) : l'inscription porte désormais la commande qui l'a
        // ouverte (OrderId, posé par CourseSales à la confirmation du
        // paiement), y compris pour un enfant (achat parent). Reste, pour les
        // inscriptions d'avant le 9.7b sans OrderId, l'ancienne
        // reconstitution : inscription « purchase » du bénéficiaire.
        var courseIds = await _db.OrderItems.AsNoTracking()
            .Where(oi => oi.OrderId == orderId && oi.CourseId != null)
            .Select(oi => oi.CourseId!.Value)
            .Distinct()
            .ToListAsync();

        if (courseIds.Count > 0)
        {
            var beneficiaryId = CourseSales.BeneficiaryOf(userId, order.Notes);
            var candidates = await _db.CourseEnrollments
                .Include(e => e.Course)
                .Where(e => e.IsActive
                         && courseIds.Contains(e.CourseId)
                         && (e.OrderId == orderId
                             || (e.OrderId == null && e.UserId == beneficiaryId && e.AccessType.ToLower() == CourseSales.AccessPurchase)))
                .ToListAsync();

            foreach (var enrollment in candidates)
            {
                var other = await CourseSales.OtherPaidOrderIdAsync(_db, enrollment.UserId, enrollment.CourseId, orderId);
                if (other != null)
                {
                    enrollment.OrderId = other; // couverte par un autre achat payé : accès conservé
                    continue;
                }
                if (enrollment.Course != null && CourseSales.IsFreeCourse(enrollment.Course))
                {
                    enrollment.AccessType = CourseSales.AccessFree; // devenue gratuite : accès conservé
                    enrollment.OrderId = null;
                    continue;
                }
                enrollment.IsActive = false;
                purchasedCourses++;
            }
            await _db.SaveChangesAsync();
        }

        // ── 3. Assignations de classe ────────────────────────────────────
        // TeacherClassesController.AssignContent ne crée pas de commande : il
        // facture l'assignation sur le solde (PriceChargedXaf > 0), sauf si
        // le professeur possède déjà le contenu par une commande payée, auquel
        // cas PriceChargedXaf = 0. Seul ce second cas dépend de la commande
        // remboursée : assignation gratuite, par l'acheteur, du contenu de
        // cette commande, postérieure à la commande, contenu payant non écrit
        // par lui, et aucune autre commande payée du même contenu. Une
        // assignation facturée sur le solde reste acquise.
        var subjectIds = await _db.OrderItems.AsNoTracking()
            .Where(oi => oi.OrderId == orderId && oi.CourseId == null && oi.SubjectId > 0)
            .Select(oi => oi.SubjectId)
            .Distinct()
            .ToListAsync();

        if (subjectIds.Count > 0)
        {
            var links = await _db.TeacherClassContents
                .Where(tcc => tcc.AssignedByUserId == userId
                           && subjectIds.Contains(tcc.SubjectId)
                           && tcc.PriceChargedXaf == 0
                           && tcc.AssignedAt >= order.CreatedAt
                           && tcc.Subject != null
                           && tcc.Subject.Price > 0
                           && tcc.Subject.AuthorUserId != userId
                           && !_db.OrderItems.Any(oi => oi.SubjectId == tcc.SubjectId
                                                     && oi.Order.UserId == userId
                                                     && oi.OrderId != orderId
                                                     && PaidOrderStatus.All.Contains(oi.Order.Status.ToLower())))
                .ToListAsync();

            if (links.Count > 0)
            {
                // Même effet que TeacherClassesController.UnassignContent.
                _db.TeacherClassContents.RemoveRange(links);
                await _db.SaveChangesAsync();
                classAssignments = links.Count;
            }
        }

        return result with
        {
            Subscriptions = subscriptions,
            SubscriptionCourseEnrollments = subscriptionCourses,
            PurchasedCourseEnrollments = purchasedCourses,
            ClassAssignments = classAssignments,
        };
    }

    /// <summary>
    /// Notification in-app + ntfy à l'acheteur. Un échec d'envoi ne remet pas
    /// en cause la décision déjà enregistrée.
    /// </summary>
    private async Task NotifyBuyerAsync(int orderId, int? buyerId, string orderNumber, decimal amount, string? paymentMethod, bool approved,
        Backend.Models.Entities.CatalogRefundDecision? credit = null, string? reason = null)
    {
        if (buyerId == null) return;
        try
        {
            // Lot 10.6 : texte dans les deux langues, choisi selon l'acheteur.
            LocalizedText title, message;
            if (approved && credit != null)
            {
                title = new("Remboursement accepté", "Refund accepted");
                var parts = new List<string>();
                var partsEn = new List<string>();
                if (credit.RefundXaf > 0)
                {
                    parts.Add($"{credit.RefundXaf:0} XAF ont été crédités sur ton portefeuille WinPlus"
                        + (credit.FeeXaf > 0 ? $" (frais Mobile Money de {credit.FeeXaf:0} XAF déduits)" : ""));
                    partsEn.Add($"{credit.RefundXaf:0} XAF have been credited to your WinPlus wallet"
                        + (credit.FeeXaf > 0 ? $" (Mobile Money fees of {credit.FeeXaf:0} XAF deducted)" : ""));
                }
                if (credit.BalancePartXaf > 0)
                {
                    parts.Add($"{credit.BalancePartXaf:0} XAF payés avec ton solde y ont été restitués");
                    partsEn.Add($"{credit.BalancePartXaf:0} XAF paid from your balance have been returned to it");
                }
                message = new($"Ta demande de remboursement pour la commande {orderNumber} a été acceptée. "
                    + (parts.Count > 0 ? string.Join(" ; ", parts) + ". " : "")
                    + "L'accès au contenu de cette commande est retiré.",
                    $"Your refund request for order {orderNumber} has been accepted. "
                    + (partsEn.Count > 0 ? string.Join("; ", partsEn) + ". " : "")
                    + "Access to the content of this order has been removed.");
            }
            else if (approved)
            {
                title = new("Remboursement accepté", "Refund accepted");
                // Commande payée sur le solde WinPlus (professeur) : le débit
                // est contre-passé dans le journal (lot 2), le montant est donc
                // effectivement recrédité.
                message = string.Equals(paymentMethod, "balance", StringComparison.OrdinalIgnoreCase)
                    ? new($"Ta demande de remboursement pour la commande {orderNumber} a été acceptée. {amount:0} XAF ont été recrédités sur ton solde WinPlus. L'accès au contenu de cette commande est retiré.",
                          $"Your refund request for order {orderNumber} has been accepted. {amount:0} XAF have been credited back to your WinPlus balance. Access to the content of this order has been removed.")
                    : new($"Ta demande de remboursement pour la commande {orderNumber} a été acceptée. L'accès au contenu de cette commande est retiré. Le reversement de {amount:0} XAF est traité séparément par le support WinPlus.",
                          $"Your refund request for order {orderNumber} has been accepted. Access to the content of this order has been removed. The repayment of {amount:0} XAF is handled separately by WinPlus support.");
            }
            else
            {
                title = new("Remboursement refusé", "Refund declined");
                message = new($"Ta demande de remboursement pour la commande {orderNumber} n'a pas été acceptée"
                    + (string.IsNullOrWhiteSpace(reason) ? "" : $" : {reason.Trim()}")
                    + ". Tu conserves l'accès au contenu acheté.",
                    $"Your refund request for order {orderNumber} has not been accepted"
                    + (string.IsNullOrWhiteSpace(reason) ? "" : $": {reason.Trim()}")
                    + ". You keep access to the content you bought.");
            }

            await _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{buyerId}", title, message,
                userId: buyerId, type: "Order", relatedEntityType: "Order", relatedEntityId: orderId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Notification de décision de remboursement non envoyée pour la commande {OrderId}", orderId);
        }
    }
}

/// <summary>Lot 9.7a : motif facultatif de la décision (communiqué à l'acheteur en cas de refus).</summary>
public record AdminRefundDecisionRequest(string? Reason);
