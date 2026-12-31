using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Repositories;
using Microsoft.EntityFrameworkCore;
using Backend.Utils;

namespace Backend.Services;

public interface IPaymentService
{
    // NotchPay operations
    Task<InitiatePaymentResponse> InitiateNotchPayAsync(int? userId, InitiatePaymentRequest request);
    Task<bool> HandleNotchPayWebhookAsync(string eventId, string eventType, NotchPayWebhookTransaction transaction);
    Task<PaymentStatusResponse> GetPaymentStatusAsync(int paymentId, int? requestingUserId, bool isAdmin);
    /// <summary>
    /// Rapprochement : interroge NotchPay et applique le résultat (même traitement que la consultation du
    /// statut). Reprend aussi un paiement confirmé dont la commande est restée en attente. Vrai si quelque
    /// chose a changé ; une panne de NotchPay ou de la base remonte à l'appelant.
    /// </summary>
    Task<bool> ReconcilePaymentAsync(int paymentId);
    /// <summary>
    /// Expire un paiement resté sans confirmation, après vérification chez NotchPay. Si NotchPay ne répond
    /// pas, rien ne change jusqu'à <see cref="PaymentService.ProviderSilenceLimit"/>. Vrai si expiré.
    /// </summary>
    Task<bool> ExpireIfUnpaidAsync(int paymentId);
    Task<PaymentHistoryResponse> GetUserPaymentHistoryAsync(int userId, int page, int limit);
    Task<PaymentHistoryResponse> GetAllPaymentsAsync(int page, int limit, string? status);
    Task<PaymentHistoryResponse> GetPaymentsByUserAsync(int userId, int page, int limit);
    Task<InitiatePaymentResponse> RetryPaymentAsync(int paymentId, int requestingUserId);

    // Legacy operations
    Task<PaymentResponse> CreatePaymentAsync(int userId, CreatePaymentRequest request);
    Task<PaymentResponse> GetPaymentByIdAsync(int id);
    Task<PaymentResponse> GetPaymentByOrderIdAsync(int orderId);
    Task<PaymentListResponse> GetUserPaymentsAsync(int userId, int page = 1, int limit = 50);
    Task<PaymentListResponse> GetPaymentsByStatusAsync(string status, int page = 1, int limit = 50);
    Task<PaymentResponse> ConfirmPaymentAsync(int id, ConfirmPaymentRequest request);
    Task<PaymentResponse> RefundPaymentAsync(int id, RefundPaymentRequest request);
    Task<bool> CancelPaymentAsync(int id);
    Task<List<PaymentResponse>> GetPendingPaymentsAsync();
    Task<List<PaymentResponse>> GetFailedPaymentsAsync();
}

public class PaymentService : IPaymentService
{
    private readonly IPaymentRepository _repository;
    private readonly IOrderService _orderService;
    private readonly INotchPayService _notchPay;
    private readonly IUserService _userService;
    private readonly INtfyService _ntfy;
    private readonly IEmailService _email;
    private readonly IAffiliateService _affiliate;
    private readonly ISubscriptionActivationService _subscriptionActivation;
    private readonly ApplicationDbContext _db;
    private readonly ILogger<PaymentService> _logger;
    private readonly IWalletService _wallet;
    private readonly IPromoCodeService _promoCodes;
    private readonly Backend.Services.Marketing.IConversionTracker? _conversions;
    private readonly ISubscriptionPaymentFailureAlerts? _failureAlerts;

    public PaymentService(
        IPaymentRepository repository,
        IOrderService orderService,
        INotchPayService notchPay,
        IUserService userService,
        INtfyService ntfy,
        IEmailService email,
        IAffiliateService affiliate,
        ISubscriptionActivationService subscriptionActivation,
        ApplicationDbContext db,
        ILogger<PaymentService> logger,
        IWalletService wallet,
        IPromoCodeService promoCodes,
        Backend.Services.Marketing.IConversionTracker? conversions = null,
        ISubscriptionPaymentFailureAlerts? failureAlerts = null)
    {
        _conversions = conversions;
        _failureAlerts = failureAlerts;
        _wallet = wallet;
        _subscriptionActivation = subscriptionActivation;
        _repository = repository;
        _orderService = orderService;
        _notchPay = notchPay;
        _userService = userService;
        _ntfy = ntfy;
        _email = email;
        _affiliate = affiliate;
        _db = db;
        _logger = logger;
        _promoCodes = promoCodes;
    }

    // ─── NotchPay operations ──────────────────────────────────────────────────

    public async Task<InitiatePaymentResponse> InitiateNotchPayAsync(int? userId, InitiatePaymentRequest request)
    {
        // [Required] + [Range(1,...)] garantissent que OrderId est non-null et valide ici
        var orderId = request.OrderId!.Value;

        var order = await _orderService.GetOrderByIdAsync(orderId)
            ?? throw new ArgumentException("Commande introuvable");

        // Décision 10.5 : aucune vérification ne portait ici ni sur le
        // propriétaire ni sur l'état de la commande. N'importe quel compte
        // pouvait lancer un paiement sur la commande d'un autre, et un nouveau
        // paiement sur une commande en demande de remboursement (ou déjà
        // réglée) la faisait repasser en failed/pending, deux états annulables
        // contournant le blocage de l'annulation directe (10.3, 10.6).
        // Le seul appelant anonyme (parcours invité) a été retiré (décision
        // 9.2) : un appelant connecté ne paie que ses propres commandes.
        // Audit des accès du 28/11/2026 : un appelant sans compte (alias
        // /confirm sans [Authorize]) sautait ce contrôle et lançait un
        // paiement sur la commande de n'importe qui. Le parcours invité
        // n'existe plus : un compte est exigé.
        if (!userId.HasValue || order.UserId != userId.Value)
            throw new UnauthorizedAccessException("Accès refusé : cette commande ne vous appartient pas.");

        var blockReason = OrderStatusRules.PaymentBlockReason(order.Status);
        if (blockReason != null)
            throw new OrderNotPayableException(blockReason);
        await EnsureBalancePartStillReservedAsync(orderId);

        // Audit des accès du 28/11/2026 : le montant venait du client et
        // n'était comparé à la commande que dans le webhook. La consultation
        // du statut soldait donc une commande de 10 000 XAF payée 100 XAF.
        // Le montant est désormais calculé ici : total de la commande moins la
        // part déjà réglée par le solde (paiement combiné).
        var expectedAmount = decimal.Round(order.TotalAmount, 0, MidpointRounding.AwayFromZero)
                             - await BalancePartAsync(orderId);
        if (expectedAmount <= 0)
            throw new OrderNotPayableException("Cette commande n'a plus de montant à régler par Mobile Money.");
        if (request.Amount != expectedAmount)
            _logger.LogWarning("Montant client {Client} XAF ignoré pour la commande {OrderId} : {Expected} XAF attendus",
                request.Amount, orderId, expectedAmount);
        request.Amount = expectedAmount;

        // Résoudre l'email et le nom : depuis le compte si connecté, depuis la requête sinon
        string email;
        string customerName;
        if (userId.HasValue)
        {
            var user = await _userService.GetUserByIdAsync(userId.Value);
            email = user?.Email ?? request.Email ?? $"user{userId}@winplus.cm";
            var fullName = $"{user?.FirstName} {user?.LastName}".Trim();
            customerName = !string.IsNullOrWhiteSpace(fullName) ? fullName : email.Split('@')[0];
        }
        else
        {
            email = request.Email ?? order.GuestEmail ?? "guest@winplus.cm";
            customerName = !string.IsNullOrWhiteSpace(order.GuestName) ? order.GuestName : email.Split('@')[0];
        }

        var payment = await _repository.CreateAsync(new Payment
        {
            OrderId    = orderId,
            UserId     = userId,
            GuestEmail = userId.HasValue ? null : email,
            Amount     = request.Amount,
            Currency   = "XAF",
            PaymentMethod = "notchpay",
            PhoneNumber   = request.Phone,
            Description   = request.Description ?? "WinPlus - Epreuves scolaires",
            Status      = "pending",
            InitiatedAt = DateTime.UtcNow,
            ExpiresAt   = DateTime.UtcNow.AddHours(1)
        });

        try
        {
            var channel = MapToNotchPayChannel(order.PaymentMethod);
            var result = await _notchPay.InitiatePaymentAsync(
                request.Phone, request.Amount, orderId,
                payment.Description!, email, customerName, channel);

            payment.NotchpayReference = result.Transaction?.Reference;
            payment.Status = MapNotchPayStatus(result.Transaction?.Status) ?? "pending";
            await _repository.UpdateAsync(payment);

            return new InitiatePaymentResponse
            {
                PaymentId = payment.Id,
                PaymentPublicId = payment.PublicId,
                NotchpayReference = payment.NotchpayReference,
                Status = payment.Status,
                AuthorizationUrl = result.AuthorizationUrl,
                Amount = request.Amount,
                Currency = "XAF",
                Message = result.Message
            };
        }
        catch (Exception ex)
        {
            payment.Status = "failed";
            payment.ErrorMessage = ex.Message;
            await _repository.UpdateAsync(payment);
            // Paiement d'abonnement : l'administrateur est prévenu (sans effet sinon).
            await AlertSubscriptionFailureAsync(payment);
            _logger.LogError(ex, "Échec initiation NotchPay pour commande {OrderId}", orderId);
            throw;
        }
    }

    public async Task<bool> HandleNotchPayWebhookAsync(string eventId, string eventType, NotchPayWebhookTransaction transaction)
    {
        if (await _repository.IsWebhookEventProcessedAsync(eventId, "notchpay"))
        {
            _logger.LogInformation("Webhook NotchPay {EventId} déjà traité, ignoré", eventId);
            return true;
        }

        var payment = string.IsNullOrEmpty(transaction.Reference)
            ? null
            : await _repository.GetByNotchpayReferenceAsync(transaction.Reference);

        // Référence marchande « WP-{commande}-{horodatage} » : on retrouve le paiement par sa commande.
        if (payment == null && transaction.Reference is { } wpRef)
        {
            var m = System.Text.RegularExpressions.Regex.Match(wpRef, @"^WP-(\d+)-");
            if (m.Success && int.TryParse(m.Groups[1].Value, out var orderIdFromRef))
                payment = await _repository.GetByOrderIdAsync(orderIdFromRef);
        }

        if (payment == null)
        {
            _logger.LogWarning("Paiement NotchPay introuvable pour référence {Ref}", transaction.Reference);
            await _repository.MarkWebhookEventProcessedAsync(eventId, "notchpay", eventType);
            return false;
        }

        string? mismatch = null;
        var alreadyProcessed = false;
        await SettleLockedAsync(payment, async () =>
        {
            // Même événement livré deux fois en même temps : le second attend le verrou, puis s'arrête ici.
            alreadyProcessed = await _repository.IsWebhookEventProcessedAsync(eventId, "notchpay");
            if (alreadyProcessed) return false;

            // Module 17, défense en profondeur : le montant annoncé par le
            // provider n'était jamais comparé ni au montant du paiement initié,
            // ni au montant de la commande. Un écart signale soit une commande
            // dont le montant a été forgé côté client, soit une notification
            // falsifiée : dans les deux cas la commande ne doit pas être
            // confirmée, et un administrateur doit le savoir.
            mismatch = await DetectAmountMismatchAsync(payment, transaction);
            if (mismatch != null)
            {
                await _repository.MarkWebhookEventProcessedAsync(eventId, "notchpay", eventType);
                return false;
            }

            // Notifications livrées dans le désordre : « en attente » reçu après la confirmation ne la défait
            // pas, et ne renvoie pas les messages de confirmation.
            var newStatus = MapNotchPayStatus(transaction.Status);
            if (newStatus == "pending" && payment.Status == "completed")
            {
                await _repository.MarkWebhookEventProcessedAsync(eventId, "notchpay", eventType);
                alreadyProcessed = true;
                return false;
            }
            payment.Status = newStatus ?? payment.Status;
            payment.Operator = transaction.Operator;

            if (payment.Status == "completed")
            {
                payment.CompletedAt = DateTime.UtcNow;
                payment.ProcessedAt = DateTime.UtcNow;
                if (payment.ErrorCode == AmountMismatchCode) payment.ErrorCode = null;
            }
            else if (payment.Status == "failed")
            {
                payment.ErrorCode = transaction.FailureCode;
                payment.ErrorMessage = transaction.FailureMessage;
            }

            await _repository.UpdateAsync(payment);
            await _repository.MarkWebhookEventProcessedAsync(eventId, "notchpay", eventType);

            // Module 19 : seul le cas confirmé était propagé à la commande, si
            // bien qu'un paiement échoué, annulé ou expiré laissait sa commande
            // "pending" à vie. Tous les cas terminaux sont désormais propagés.
            return true;
        });

        if (alreadyProcessed)
        {
            _logger.LogInformation("Webhook NotchPay {EventId} déjà traité, ignoré", eventId);
            return true;
        }
        if (mismatch != null)
        {
            await RejectMismatchAsync(payment, mismatch, $"Webhook NotchPay {eventId}");
            return false;
        }

        // Paiement confirmé : client prévenu et commission posée par SettleLockedAsync, comme par toute autre voie.
        if (payment.Status == "failed")
        {
            await _ntfy.PublishLocalizedAsync(_db,
                topic: $"winplus-user-{payment.UserId}",
                title: new("Paiement échoué", "Payment failed"),
                message: new("Votre paiement n'a pas pu être traité. Veuillez réessayer.",
                             "Your payment could not be processed. Please try again."),
                priority: "high",
                tags: new[] { "x", "credit_card" },
                userId: payment.UserId,
                type: "payment");
        }

        // Abonnement non réglé (refus, échec Mobile Money, expiration) : alerte administrateur.
        if (payment.Status is "failed" or "expired")
            await AlertSubscriptionFailureAsync(payment);

        _logger.LogInformation("Webhook NotchPay {EventId} traité → statut {Status}", eventId, payment.Status);
        return true;
    }

    /// <summary>
    /// Statut de commande correspondant à un statut de paiement terminal
    /// (Module 19), ou null si le paiement n'est pas encore terminal.
    ///
    /// Un paiement expiré n'a pas de statut de commande dédié dans la liste
    /// blanche de OrderService : il partage l'état final « échoué », la
    /// distinction restant portée par le paiement lui-même. Une commande dans
    /// cet état n'est pas un cul-de-sac : la relance de paiement la ramène en
    /// attente (voir RetryPaymentAsync).
    /// </summary>
    private static string? MapPaymentStatusToOrderStatus(string paymentStatus) => paymentStatus switch
    {
        "completed" => "completed",
        "failed" => "failed",
        "expired" => "failed",
        "cancelled" => "cancelled",
        _ => null,
    };

    /// <summary>
    /// Propage l'état terminal d'un paiement à sa commande, par la voie
    /// contrôlée à liste blanche plutôt que par une écriture directe.
    ///
    /// Appelée seulement par <see cref="SettleLockedAsync"/>, sous verrou et dans sa transaction. Une
    /// commande qui ne peut pas être confirmée fait échouer l'ensemble : le paiement n'est jamais enregistré
    /// « completed » à côté d'une commande restée en attente. Les étapes suivantes (portefeuille,
    /// abonnement, code promo) n'échouent jamais l'opération : l'argent est encaissé.
    /// </summary>
    private async Task<Settlement> PropagatePaymentStatusToOrderAsync(Payment payment)
    {
        var orderStatus = MapPaymentStatusToOrderStatus(payment.Status);
        if (orderStatus == null) return Settlement.None;
        var alreadyOpen = false;

        try
        {
            // Cas de course signalé plutôt qu'écrasé silencieusement : un
            // paiement confirmé après que sa commande a déjà été marquée
            // échouée doit laisser une trace exploitable.
            var current = await _db.Orders.AsNoTracking()
                .FirstOrDefaultAsync(o => o.Id == payment.OrderId);

            alreadyOpen = PaidOrderStatus.IsPaid(current?.Status);

            // Une tentative ratée ne ferme pas une commande déjà encaissée par une autre : le rapprochement l'ouvrira.
            if (orderStatus != "completed" && await HasOtherCompletedPaymentAsync(payment)) return Settlement.None;

            if (current != null &&
                string.Equals(current.Status, "failed", StringComparison.OrdinalIgnoreCase) &&
                orderStatus == "completed")
            {
                _logger.LogWarning(
                    "Commande {OrderId} déjà marquée échouée alors que le paiement {PaymentId} est confirmé : " +
                    "cas de course, la commande est repassée à confirmée et doit être vérifiée.",
                    payment.OrderId, payment.Id);
            }

            // Décision 10.9 : un paiement resté en cours pendant qu'une demande
            // de remboursement était faite (ou sur une commande déjà réglée) ne
            // doit pas, à son échec, expiration ou annulation tardive, ramener
            // la commande à un état annulable. Le statut du paiement a déjà été
            // enregistré par l'appelant ; seule la propagation est ignorée.
            if (current != null && OrderStatusRules.BlocksAutomaticTransition(current.Status, orderStatus))
            {
                _logger.LogWarning(
                    "Commande {OrderId} en statut protégé {CurrentStatus} : propagation du statut {TargetStatus} " +
                    "du paiement {PaymentId} ignorée (décision 10.9).",
                    payment.OrderId, current.Status, orderStatus, payment.Id);
                return orderStatus == "completed" ? Settlement.Closed : Settlement.None;
            }

            await _orderService.UpdateOrderStatusAsync(payment.OrderId, orderStatus);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Impossible de mettre à jour le statut de la commande {OrderId} vers {Status}",
                payment.OrderId, orderStatus);
            if (orderStatus == "completed") throw;
            return Settlement.None;
        }

        // Lot 2, Module 1 : traduction de la commande en écritures du journal
        // (vente catalogue créditée à l'auteur, recharge de portefeuille).
        // Idempotente ; un échec est rattrapé par WalletReconciliationService
        // et ne doit jamais faire perdre la confirmation du paiement.
        try
        {
            await InSavepointAsync(() => _wallet.SyncOrderAsync(payment.OrderId));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Écritures de portefeuille de la commande {OrderId} non posées (réconciliation à venir)", payment.OrderId);
        }

        if (orderStatus != "completed") return Settlement.None;

        // Module 18 (correction §7.3 du suivi) : une commande d'abonnement
        // confirmée doit produire une vraie ligne Subscriptions. C'était le
        // chaînon manquant du point 3.1.11 le paiement aboutissait, et
        // l'abonnement n'existait nulle part, ce qui laissait le mur payant du
        // Module 17 bloquer un client qui venait de payer.
        //
        // Placé ici plutôt que dans la seule branche du webhook : les deux
        // chemins de confirmation (notification NotchPay et synchronisation
        // par consultation de statut) passent par cette méthode, et le second
        // est le filet de secours quand la notification ne parvient pas.
        // L'activation est idempotente, un rejeu n'empile pas les abonnements.
        try
        {
            await InSavepointAsync(() => _subscriptionActivation.ActivateFromOrderAsync(payment.OrderId));
        }
        catch (Exception ex)
        {
            // Ne fait jamais échouer la confirmation du paiement : l'argent est
            // encaissé, et un abonnement manquant est rattrapable, alors que
            // rejeter la notification ferait reperdre la confirmation.
            _logger.LogError(ex,
                "Paiement {PaymentId} confirmé mais activation de l'abonnement de la commande {OrderId} en échec",
                payment.Id, payment.OrderId);
        }

        // Module 34 : le code promo n'est rattaché à la commande (usage
        // décompté) qu'ici, à la confirmation du paiement — jamais à la
        // création de la commande (décision §5.5.O). Même raison de ne jamais
        // faire échouer la confirmation qu'au-dessus : l'argent est encaissé.
        try
        {
            var order = await _db.Orders.AsNoTracking()
                .Where(o => o.Id == payment.OrderId)
                .Select(o => new { o.PromoCode, o.UserId })
                .FirstOrDefaultAsync();
            if (order is { PromoCode: { Length: > 0 }, UserId: not null })
                await InSavepointAsync(() => _promoCodes.ApplyPromoCodeAsync(order.UserId.Value, payment.OrderId, order.PromoCode));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Paiement {PaymentId} confirmé mais application du code promo de la commande {OrderId} en échec",
                payment.Id, payment.OrderId);
        }

        // Programme d'affiliation : commission si la commande porte un code de parrainage (Order.ReferralCode).
        // Idempotente ; les erreurs sont avalées par le service, le point de reprise protège la transaction.
        try
        {
            await InSavepointAsync(() => _affiliate.RecordCommissionForOrderAsync(payment.OrderId));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Commission d'affiliation de la commande {OrderId} non posée", payment.OrderId);
        }

        return alreadyOpen ? Settlement.AlreadyOpen : Settlement.Opened;
    }

    /// <summary>Effet d'un paiement sur sa commande : aucun, ouverte à l'instant, déjà ouverte, ou fermée (annulée, remboursée).</summary>
    private enum Settlement { None, Opened, AlreadyOpen, Closed }

    private Task<bool> HasOtherCompletedPaymentAsync(Payment payment) =>
        _db.Payments.AsNoTracking().AnyAsync(p => p.OrderId == payment.OrderId && p.Id != payment.Id && p.Status == "completed");

    /// <summary>
    /// Point de passage unique de toutes les confirmations (notification, consultation du statut,
    /// rapprochement, relance) : verrou de l'acheteur, paiement relu, <paramref name="apply"/> puis
    /// propagation à la commande, dans une seule transaction. Deux confirmations simultanées du même
    /// paiement passent l'une après l'autre, et la seconde trouve les écritures de la première : un seul
    /// abonnement, un seul usage de code promo (ni l'un ni l'autre n'a d'index unique par commande).
    /// <paramref name="apply"/> met à jour le paiement et renvoie faux s'il n'y a rien à propager. Aucun
    /// appel réseau ici : le verrou reste court.
    /// </summary>
    private async Task<bool> SettleLockedAsync(Payment payment, Func<Task<bool>> apply)
    {
        var applied = false;
        string? before = null;
        Settlement outcome;
        try
        {
            // Paiement sans compte : le verrou porte sur la commande (identifiants négatifs, jamais un compte).
            outcome = await _wallet.RunLockedAsync(payment.UserId ?? -payment.OrderId, async () =>
            {
                await _db.Entry(payment).ReloadAsync();
                before = payment.Status;
                applied = await apply();
                return applied ? await PropagatePaymentStatusToOrderAsync(payment) : Settlement.None;
            });
        }
        catch
        {
            // Transaction annulée : l'objet en mémoire ne doit pas annoncer un statut qui n'est pas en base.
            try { await _db.Entry(payment).ReloadAsync(); }
            catch (Exception ex) { _logger.LogDebug(ex, "Paiement {PaymentId} non relu après échec", payment.Id); }
            throw;
        }

        if (outcome is Settlement.Opened or Settlement.AlreadyOpen)
        {
            // Une lecture faite avant la validation a pu remettre en cache les droits d'avant l'achat.
            Backend.Services.Entitlements.EntitlementService.InvalidateAll();

            // Lot 10.3 : conversion serveur (GA4, export Google Ads). Écriture en
            // base seulement, l'envoi réseau est fait en arrière-plan ; ne lève
            // jamais et ne fait rien sans consentement. Toutes les confirmations
            // passent ici, l'index unique évite tout doublon. Après la validation :
            // elle relit la commande sur une autre connexion.
            if (_conversions != null)
                await _conversions.RecordOrderPurchaseAsync(payment.OrderId);
        }

        // Seule l'ouverture prévient le client : ni un rejeu, ni une seconde voie ne renvoie les messages.
        if (outcome == Settlement.Opened) await NotifyPaymentConfirmedAsync(payment);

        // Argent encaissé à l'instant sans rien ouvrir : un administrateur décide, aucun remboursement automatique.
        if (before != "completed" && payment.Status == "completed")
        {
            if (outcome == Settlement.Closed) await AlertPaidWithoutAccessAsync(payment);
            else if (outcome == Settlement.AlreadyOpen && await HasOtherCompletedPaymentAsync(payment))
                await AlertAdminAsync(payment, "Commande payée deux fois",
                    $"{await DescribeAsync(payment)} Cette commande était déjà réglée par un autre paiement. " +
                    "Aucun remboursement automatique : décision à prendre.");
        }
        return applied;
    }

    private async Task AlertPaidWithoutAccessAsync(Payment payment)
    {
        var status = await _db.Orders.AsNoTracking().Where(o => o.Id == payment.OrderId).Select(o => o.Status).FirstOrDefaultAsync();
        var label = string.Equals(status, "refunded", StringComparison.OrdinalIgnoreCase) ? "remboursée" : "annulée";
        await AlertAdminAsync(payment, $"Paiement reçu sur une commande {label}",
            $"{await DescribeAsync(payment)} La commande était {label} : l'accès reste fermé. " +
            "Aucun remboursement automatique : décision à prendre.");
    }

    /// <summary>Commande, montant, référence et client, pour une alerte administrateur exploitable.</summary>
    private async Task<string> DescribeAsync(Payment payment)
    {
        var number = await _db.Orders.AsNoTracking().Where(o => o.Id == payment.OrderId).Select(o => o.OrderNumber).FirstOrDefaultAsync();
        return $"Commande {number} (#{payment.OrderId}), {payment.Amount:0} {payment.Currency}, référence NotchPay " +
               $"{payment.NotchpayReference ?? "absente"}, paiement #{payment.Id}, " +
               (payment.UserId is int userId ? $"utilisateur #{userId}." : "client sans compte.");
    }

    /// <summary>L'alerte ne fait jamais échouer le traitement du paiement.</summary>
    private async Task AlertAdminAsync(Payment payment, string title, string message)
    {
        _logger.LogWarning("{Title} : {Message}", title, message);
        try
        {
            await _ntfy.PublishAdminAsync(title: title, message: message, priority: "urgent",
                tags: new[] { "rotating_light", "moneybag" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Alerte administrateur « {Title} » non envoyée (paiement {PaymentId})", title, payment.Id);
        }
    }

    /// <summary>Message et e-mail au client dont la commande vient de s'ouvrir, quelle que soit la voie.</summary>
    private async Task NotifyPaymentConfirmedAsync(Payment payment)
    {
        // Notification push awaitée : en fire-and-forget, le DbContext (scope
        // requête) peut être détruit avant la fin de l'appel HTTP vers ntfy.
        // Lot 10.6 : dans la langue du compte (User.Locale).
        if (payment.UserId != null)
        {
            try
            {
                await _ntfy.PublishLocalizedAsync(_db,
                    topic: $"winplus-user-{payment.UserId}",
                    title: new("Paiement reçu", "Payment received"),
                    message: new($"Votre paiement de {payment.Amount} XAF a été confirmé.",
                                 $"Your payment of {payment.Amount} XAF has been confirmed."),
                    priority: "high",
                    tags: new[] { "white_check_mark", "moneybag" },
                    userId: payment.UserId,
                    type: "payment");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification de confirmation non envoyée pour le paiement {PaymentId}", payment.Id);
            }
        }

        // Attendu lui aussi : lancé sans l'être, il utilisait la connexion de la requête en même temps
        // qu'elle (30/11/2026 : e-mail jamais envoyé). La méthode attrape ses propres erreurs.
        await SendConfirmationEmailAsync(payment);
    }

    /// <summary>
    /// Étape secondaire isolée : sous PostgreSQL, une erreur SQL rend toute la transaction inutilisable.
    /// Le point de reprise limite l'échec à cette étape et garde la confirmation du paiement.
    /// </summary>
    private async Task InSavepointAsync(Func<Task> step)
    {
        const string name = "etape_paiement";
        var tx = _db.Database.IsRelational() ? _db.Database.CurrentTransaction : null;
        if (tx == null) { await step(); return; }
        await tx.CreateSavepointAsync(name);
        try
        {
            await step();
            // Échoue si l'étape a avalé une erreur SQL : la transaction serait sinon annulée en silence.
            await tx.ReleaseSavepointAsync(name);
        }
        catch
        {
            await tx.RollbackToSavepointAsync(name);
            throw;
        }
    }

    /// <summary>Marque posée sur <c>Payment.ErrorCode</c> : écart déjà signalé, à vérifier à la main.</summary>
    public const string AmountMismatchCode = "amount_mismatch";

    /// <summary>
    /// Écart de montant ou de devise : rien n'est ouvert, l'administrateur est alerté une seule fois par
    /// paiement (le rapprochement repasse toutes les 15 minutes).
    /// </summary>
    private async Task RejectMismatchAsync(Payment payment, string mismatch, string origin)
    {
        _logger.LogError("{Origin} rejeté : {Reason} (paiement {PaymentId}, commande {OrderId})",
            origin, mismatch, payment.Id, payment.OrderId);
        if (payment.ErrorCode == AmountMismatchCode) return;

        payment.ErrorCode = AmountMismatchCode;
        await _repository.UpdateAsync(payment);
        await AlertAdminAsync(payment, "Écart de montant sur un paiement",
            $"{await DescribeAsync(payment)} {mismatch}. La commande n'a pas été confirmée, vérification manuelle requise.");
    }

    /// <summary>Durée après l'échéance pendant laquelle un silence de NotchPay suspend l'expiration.</summary>
    public static readonly TimeSpan ProviderSilenceLimit = TimeSpan.FromHours(24);

    public async Task<bool> ExpireIfUnpaidAsync(int paymentId)
    {
        var payment = await _repository.GetByIdAsync(paymentId);
        if (payment is not { Status: "pending" }) return false;

        var unverified = false;
        try
        {
            if (await SyncWithProviderAsync(payment)) return false;
        }
        catch (Exception ex)
        {
            var due = payment.ExpiresAt ?? payment.InitiatedAt;
            if (due > DateTime.UtcNow - ProviderSilenceLimit)
            {
                _logger.LogWarning(ex, "Paiement {PaymentId} non expiré : vérification NotchPay impossible, nouvel essai au prochain passage", payment.Id);
                return false;
            }
            unverified = true;
        }

        var expired = await SettleLockedAsync(payment, async () =>
        {
            if (payment.Status != "pending") return false;
            payment.Status = "expired";
            payment.ErrorMessage = "Paiement expiré après 1 heure sans confirmation";
            await _repository.UpdateAsync(payment);
            return true;
        });
        if (!expired) return false;

        await AlertSubscriptionFailureAsync(payment);
        if (unverified)
            await AlertAdminAsync(payment, "Paiement expiré, non vérifié chez NotchPay",
                $"{await DescribeAsync(payment)} NotchPay ne répond pas pour ce paiement depuis plus de " +
                $"{ProviderSilenceLimit.TotalHours:0} heures. Vérifier à la main s'il a été encaissé.");
        return true;
    }

    public async Task<bool> ReconcilePaymentAsync(int paymentId)
    {
        var payment = await _repository.GetByIdAsync(paymentId);
        return payment != null && await SyncWithProviderAsync(payment);
    }

    /// <summary>
    /// Interroge NotchPay puis applique le résultat à un paiement en attente, à un paiement expiré que le
    /// client a finalement validé, ou à un paiement confirmé dont la commande n'a jamais été ouverte
    /// (<see cref="IPaymentRepository.IsPaidButUnopenedAsync"/>).
    /// Montant et devise contrôlés comme pour la notification.
    /// </summary>
    private async Task<bool> SyncWithProviderAsync(Payment payment)
    {
        var reference = payment.NotchpayReference;
        if (string.IsNullOrEmpty(reference)) return false;

        var tx = await _notchPay.GetTransactionStatusAsync(reference);
        var newStatus = MapNotchPayStatus(tx.Status);
        if (newStatus is null or "pending") return false;

        string? mismatch = null;
        var applied = await SettleLockedAsync(payment, async () =>
        {
            // Relu sous verrou : une notification a pu passer, ou le paiement être relancé, pendant l'appel.
            if (payment.NotchpayReference != reference) return false;
            var resume = payment.Status == "completed" && newStatus == "completed"
                && await _repository.IsPaidButUnopenedAsync(payment.Id);
            var late = payment.Status == "expired" && newStatus == "completed";
            if (payment.Status != "pending" && !resume && !late) return false;

            // Audit des accès du 28/11/2026 : même contrôle de montant que le webhook.
            mismatch = await DetectAmountMismatchAsync(payment, new NotchPayWebhookTransaction
                { Status = tx.Status, Amount = tx.Amount, Currency = tx.Currency });
            // Paiement combiné dont l'échec a déjà rendu la part solde : le complément seul ne paie pas la commande.
            if (mismatch == null && newStatus == "completed" && await IsBalancePartReturnedAsync(payment.OrderId)
                && await _db.Orders.AsNoTracking().AnyAsync(o => o.Id == payment.OrderId && (o.Status.ToLower() == "pending" || o.Status.ToLower() == "failed")))
                mismatch = "la part réglée par le solde a déjà été restituée au client, le complément seul ne couvre pas la commande";
            if (mismatch != null) return false;
            if (resume)
            {
                _logger.LogWarning("Paiement {PaymentId} confirmé mais commande {OrderId} jamais ouverte : reprise",
                    payment.Id, payment.OrderId);
                return true;
            }

            payment.Status = newStatus;
            payment.Operator = tx.Operator ?? payment.Operator;
            if (newStatus == "completed")
            {
                payment.CompletedAt = DateTime.UtcNow;
                if (payment.ErrorCode == AmountMismatchCode) payment.ErrorCode = null;
            }
            if (newStatus == "failed")
            {
                payment.ErrorCode = tx.FailureCode;
                payment.ErrorMessage = tx.FailureMessage;
            }
            await _repository.UpdateAsync(payment);
            return true;
        });

        if (mismatch != null) await RejectMismatchAsync(payment, mismatch, "Synchronisation NotchPay");
        if (applied && payment.Status is ("failed" or "expired")) await AlertSubscriptionFailureAsync(payment);
        return applied;
    }

    /// <summary>
    /// Décrit l'écart de montant constaté sur une notification de paiement,
    /// ou null si tout concorde (Module 17, point 4).
    ///
    /// Deux comparaisons distinctes, car elles détectent deux fraudes
    /// différentes : le montant notifié face au montant réellement initié
    /// (notification falsifiée ou paiement partiel accepté par le provider),
    /// et le montant du paiement face au total de la commande (montant forgé
    /// côté client au moment de la commande).
    ///
    /// Le contrôle ne s'applique qu'aux notifications qui confirment un
    /// encaissement : un échec, une annulation ou une expiration doivent
    /// continuer d'être propagés même si le provider ne renvoie pas de
    /// montant, sans quoi la correction figerait à nouveau des commandes en
    /// attente. XAF étant sans sous-unité, la comparaison se fait à
    /// l'unité près.
    /// </summary>
    private async Task<string?> DetectAmountMismatchAsync(Payment payment, NotchPayWebhookTransaction transaction)
    {
        if (MapNotchPayStatus(transaction.Status) != "completed")
            return null;

        static decimal Xaf(decimal value) => decimal.Round(value, 0, MidpointRounding.AwayFromZero);

        if (transaction.Amount.HasValue && Xaf(transaction.Amount.Value) != Xaf(payment.Amount))
        {
            return $"montant notifié {Xaf(transaction.Amount.Value)} XAF ≠ montant du paiement {Xaf(payment.Amount)} XAF";
        }

        if (!string.IsNullOrWhiteSpace(transaction.Currency) &&
            !string.Equals(transaction.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return $"devise notifiée {transaction.Currency} ≠ devise du paiement {payment.Currency}";
        }

        var order = await _db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == payment.OrderId);

        if (order == null)
            return $"commande {payment.OrderId} introuvable";

        // Le total de la commande est le montant net attendu : la remise est
        // déjà déduite de TotalAmount au moment de la création (voir
        // OrderService). Aucune tolérance n'est acceptée, le XAF n'ayant pas
        // de sous-unité.
        // Lot 2 (paiement combiné solde + Mobile Money, TC-CAT-11) : la part
        // déjà débitée du solde dans le journal est déduite du montant attendu.
        var balancePart = await BalancePartAsync(order.Id);
        var expected = Xaf(order.TotalAmount) - balancePart;
        if (Xaf(payment.Amount) != expected)
        {
            return balancePart > 0
                ? $"montant du paiement {Xaf(payment.Amount)} XAF ≠ complément attendu {expected} XAF (total {Xaf(order.TotalAmount)} XAF, part solde {balancePart} XAF)"
                : $"montant du paiement {Xaf(payment.Amount)} XAF ≠ total de la commande {Xaf(order.TotalAmount)} XAF";
        }

        return null;
    }

    /// <summary>Part d'une commande réglée par le solde (paiement combiné), lue dans le journal ; 0 sinon.</summary>
    private async Task<decimal> BalancePartAsync(int orderId)
    {
        // Débit du solde (professeur, élève) ou, pour l'achat d'un parent pour
        // son enfant, débit du portefeuille parent en deux écritures
        // (dotation, recharge) : toutes sont lues (WalletService.BalancePartKeys).
        var part = 0m;
        foreach (var key in WalletService.BalancePartKeys(orderId))
        {
            var debit = await _wallet.FindByKeyAsync(key);
            if (debit != null) part += -debit.Amount;
        }
        return part;
    }

    /// <summary>
    /// Paiement combiné dont la part solde a déjà été restituée (complément en
    /// échec) : un nouveau paiement Mobile Money ne couvrirait plus le total.
    /// La commande doit être repassée.
    /// </summary>
    private async Task EnsureBalancePartStillReservedAsync(int orderId)
    {
        if (await IsBalancePartReturnedAsync(orderId))
            throw new OrderNotPayableException(
                "Cette commande combinait ton solde et Mobile Money ; le complément n'a pas abouti et ton solde a été restitué. Repasse la commande depuis ton panier.");
    }

    private async Task<bool> IsBalancePartReturnedAsync(int orderId)
    {
        foreach (var key in WalletService.BalancePartKeys(orderId))
        {
            var debit = await _wallet.FindByKeyAsync(key);
            if (debit == null) continue;
            if (await _db.WalletTransactions.AsNoTracking().AnyAsync(t => t.ReversesEntryId == debit.Id))
                return true;
        }
        return false;
    }

    private async Task SendConfirmationEmailAsync(Payment payment)
    {
        try
        {
            // Résoudre email + prénom
            string? recipientEmail = null;
            string firstName = "là";
            // Lot 10.6 : langue du compte ; un invité reçoit le français.
            string locale = "fr";

            if (payment.UserId.HasValue)
            {
                var user = await _userService.GetUserByIdAsync(payment.UserId.Value);
                if (user != null)
                {
                    recipientEmail = user.Email;
                    firstName = user.FirstName ?? user.Email?.Split('@')[0] ?? "là";
                    locale = user.Locale;
                }
            }
            else
            {
                recipientEmail = payment.GuestEmail;
            }

            if (string.IsNullOrEmpty(recipientEmail))
            {
                _logger.LogWarning("Impossible d'envoyer l'email de confirmation : email introuvable pour paiement {PaymentId}", payment.Id);
                return;
            }

            // Charger les épreuves de la commande
            // B1 (achat de formation) : OrderItem.SubjectId est désormais
            // nullable  une ligne Course (SubjectId null) ne correspond à
            // aucun Subject et sort donc naturellement de cette jointure.
            // L'email de confirmation détaillé par épreuve reste scopé au
            // catalogue Subject (point ouvert : une formation achetée n'est
            // pas encore listée nommément dans cet email, seul le montant
            // total payé l'est via SendPaymentConfirmationAsync côté commande).
            var purchasedItems = await _db.OrderItems
                .Where(oi => oi.OrderId == payment.OrderId && oi.SubjectId != null)
                .Join(_db.Subjects, oi => oi.SubjectId!.Value, s => s.Id, (oi, s) => new { s.Title, SubjectId = oi.SubjectId!.Value })
                .ToListAsync();

            var items = purchasedItems
                .Where(i => !string.IsNullOrEmpty(i.Title))
                .Select(i => (i.Title, i.SubjectId));

            var reference = payment.NotchpayReference ?? $"WP-{payment.Id}";
            var completedAt = payment.CompletedAt ?? DateTime.UtcNow;

            await _email.SendPaymentConfirmationAsync(
                recipientEmail, firstName, payment.Amount, reference, completedAt, items, locale);

            _logger.LogInformation("Email de confirmation envoyé à {Email} pour paiement {PaymentId}", recipientEmail, payment.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors de l'envoi de l'email de confirmation pour paiement {PaymentId}", payment.Id);
        }
    }

    public async Task<PaymentStatusResponse> GetPaymentStatusAsync(int paymentId, int? requestingUserId, bool isAdmin)
    {
        var payment = await _repository.GetByIdAsync(paymentId)
            ?? throw new ArgumentException("Paiement introuvable");

        // Audit des accès du 28/11/2026 : un paiement sans compte (ancien
        // parcours invité) était lisible par n'importe qui, téléphone et
        // e-mail compris. Seuls son titulaire et un administrateur le lisent.
        if (!isAdmin && (payment.UserId == null || payment.UserId != requestingUserId))
            throw new UnauthorizedAccessException("Accès refusé");

        // Sync with NotchPay if still pending and reference exists
        if (payment.Status == "pending" && !string.IsNullOrEmpty(payment.NotchpayReference))
        {
            try
            {
                await SyncWithProviderAsync(payment);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Impossible de synchroniser le statut NotchPay pour {Ref}", payment.NotchpayReference);
            }
        }

        // Lot 10.3 : le numéro de commande sert de transaction_id à l'achat
        // de secours envoyé par le web, identique à la conversion serveur.
        if (payment.Order == null)
        {
            try { await _db.Entry(payment).Reference(p => p.Order).LoadAsync(); }
            catch (Exception ex) { _logger.LogDebug(ex, "Commande du paiement {PaymentId} non chargée", payment.Id); }
        }

        return MapToStatusResponse(payment);
    }

    public async Task<PaymentHistoryResponse> GetUserPaymentHistoryAsync(int userId, int page, int limit)
    {
        var payments = await _repository.GetByUserIdAsync(userId, page, limit);
        var total = await _repository.GetCountByUserIdAsync(userId);
        return new PaymentHistoryResponse
        {
            Payments = payments.Select(MapToStatusResponse).ToList(),
            Total = total,
            Page = page,
            Limit = limit
        };
    }

    public async Task<PaymentHistoryResponse> GetAllPaymentsAsync(int page, int limit, string? status)
    {
        var payments = string.IsNullOrEmpty(status)
            ? await _repository.GetAllAsync(page, limit)
            : await _repository.GetByStatusAsync(status, page, limit);

        var total = await _repository.GetTotalCountAsync();

        return new PaymentHistoryResponse
        {
            Payments = payments.Select(MapToStatusResponse).ToList(),
            Total = total,
            Page = page,
            Limit = limit
        };
    }

    public async Task<PaymentHistoryResponse> GetPaymentsByUserAsync(int userId, int page, int limit)
    {
        var payments = await _repository.GetByUserIdAsync(userId, page, limit);
        var total = await _repository.GetCountByUserIdAsync(userId);
        return new PaymentHistoryResponse
        {
            Payments = payments.Select(MapToStatusResponse).ToList(),
            Total = total,
            Page = page,
            Limit = limit
        };
    }

    public async Task<InitiatePaymentResponse> RetryPaymentAsync(int paymentId, int requestingUserId)
    {
        var payment = await _repository.GetByIdAsync(paymentId)
            ?? throw new ArgumentException("Paiement introuvable");

        if (payment.UserId != requestingUserId)
            throw new UnauthorizedAccessException("Accès refusé");

        // Module 19 : la condition n'acceptait que "failed", ce qui faisait
        // d'"expired" un cul-de-sac : le service d'expiration passe un
        // paiement en attente à expiré au bout d'une heure, et plus rien ne
        // pouvait alors le relancer, laissant la commande bloquée. Les deux
        // états terminaux non confirmés sont désormais relançables ; un
        // paiement annulé reste volontairement exclu, c'est une décision
        // explicite de l'utilisateur.
        if (payment.Status != "failed" && payment.Status != "expired")
            throw new InvalidOperationException("Seuls les paiements échoués ou expirés peuvent être réessayés");

        if ((payment.RetryCount ?? 0) >= 3)
            throw new InvalidOperationException("Nombre maximum de tentatives atteint");

        // Décision 10.5 : la relance repasse la commande en pending (voir plus
        // bas), état annulable. Sur une commande en demande de remboursement
        // ou déjà réglée, c'était un contournement du blocage de l'annulation
        // directe (10.3, 10.6). Même règle que l'initiation d'un paiement.
        var order = await _orderService.GetOrderByIdAsync(payment.OrderId)
            ?? throw new ArgumentException("Commande introuvable");

        var blockReason = OrderStatusRules.PaymentBlockReason(order.Status);
        if (blockReason != null)
            throw new OrderNotPayableException(blockReason);
        await EnsureBalancePartStillReservedAsync(order.Id);

        var user = await _userService.GetUserByIdAsync(requestingUserId)
            ?? throw new ArgumentException("Utilisateur introuvable");

        payment.RetryCount = (payment.RetryCount ?? 0) + 1;
        payment.Status = "pending";
        payment.ErrorMessage = null;
        payment.ErrorCode = null;
        payment.ExpiresAt = DateTime.UtcNow.AddHours(1);

        try
        {
            var email = user.Email ?? $"user{requestingUserId}@winplus.cm";
            var fullName = $"{user.FirstName} {user.LastName}".Trim();
            var customerName = !string.IsNullOrWhiteSpace(fullName) ? fullName : email.Split('@')[0];
            var channel = PhoneNumbers.CameroonMobileMoneyChannel(payment.PhoneNumber ?? "");
            var result = await _notchPay.InitiatePaymentAsync(
                payment.PhoneNumber!, payment.Amount, payment.OrderId,
                payment.Description ?? "WinPlus - Epreuves scolaires", email, customerName, channel);

            payment.NotchpayReference = result.Transaction?.Reference;
            payment.Status = MapNotchPayStatus(result.Transaction?.Status) ?? "pending";
            await _repository.UpdateAsync(payment);

            // La commande avait été marquée échouée par la propagation de
            // l'échec ou de l'expiration : une relance en cours la ramène en
            // attente, sans quoi elle resterait échouée même après une
            // confirmation réussie (Module 19).
            if (payment.Status == "pending")
            {
                try { await _orderService.UpdateOrderStatusAsync(payment.OrderId, "pending"); }
                catch (Exception ex) { _logger.LogError(ex, "Impossible de rouvrir la commande {OrderId} lors de la relance", payment.OrderId); }
            }
            else
            {
                try { await SettleLockedAsync(payment, () => Task.FromResult(true)); }
                catch (Exception ex) { _logger.LogError(ex, "Commande {OrderId} non mise à jour lors de la relance (rapprochement à venir)", payment.OrderId); }
            }

            return new InitiatePaymentResponse
            {
                PaymentId = payment.Id,
                PaymentPublicId = payment.PublicId,
                NotchpayReference = payment.NotchpayReference,
                Status = payment.Status,
                AuthorizationUrl = result.AuthorizationUrl,
                Amount = payment.Amount,
                Currency = "XAF",
                Message = result.Message
            };
        }
        catch (Exception ex)
        {
            payment.Status = "failed";
            payment.ErrorMessage = ex.Message;
            await _repository.UpdateAsync(payment);
            // Paiement d'abonnement : l'administrateur est prévenu (sans effet sinon).
            await AlertSubscriptionFailureAsync(payment);
            throw;
        }
    }

    // ─── Legacy operations ────────────────────────────────────────────────────

    public async Task<PaymentResponse> CreatePaymentAsync(int userId, CreatePaymentRequest request)
    {
        var order = await _orderService.GetOrderByIdAsync(request.OrderId)
            ?? throw new ArgumentException("Commande non trouvée");

        var payment = new Payment
        {
            OrderId = request.OrderId,
            UserId = userId,
            Amount = request.Amount,
            Currency = request.Currency,
            PaymentMethod = request.PaymentMethod,
            Description = request.Description,
            Status = "pending",
            Metadata = request.Metadata,
            InitiatedAt = DateTime.UtcNow
        };

        var created = await _repository.CreateAsync(payment);
        _logger.LogInformation("Paiement créé: {PaymentId} pour la commande {OrderId}", created.Id, request.OrderId);
        return MapToResponse(created);
    }

    public async Task<PaymentResponse> GetPaymentByIdAsync(int id)
    {
        var payment = await _repository.GetByIdAsync(id)
            ?? throw new ArgumentException("Paiement non trouvé");
        return MapToResponse(payment);
    }

    public async Task<PaymentResponse> GetPaymentByOrderIdAsync(int orderId)
    {
        var payment = await _repository.GetByOrderIdAsync(orderId)
            ?? throw new ArgumentException("Paiement non trouvé pour cette commande");
        return MapToResponse(payment);
    }

    public async Task<PaymentListResponse> GetUserPaymentsAsync(int userId, int page = 1, int limit = 50)
    {
        var payments = await _repository.GetByUserIdAsync(userId, page, limit);
        var total = await _repository.GetTotalCountAsync();
        return new PaymentListResponse
        {
            Payments = payments.Select(MapToResponse).ToList(),
            Total = total,
            Page = page,
            Limit = limit
        };
    }

    public async Task<PaymentListResponse> GetPaymentsByStatusAsync(string status, int page = 1, int limit = 50)
    {
        var payments = await _repository.GetByStatusAsync(status, page, limit);
        var total = await _repository.GetTotalCountAsync();
        return new PaymentListResponse
        {
            Payments = payments.Select(MapToResponse).ToList(),
            Total = total,
            Page = page,
            Limit = limit
        };
    }

    public async Task<PaymentResponse> ConfirmPaymentAsync(int id, ConfirmPaymentRequest request)
    {
        var payment = await _repository.GetByIdAsync(id)
            ?? throw new ArgumentException("Paiement non trouvé");

        if (payment.Status != "pending")
            throw new InvalidOperationException("Seuls les paiements en attente peuvent être confirmés");

        payment.Status = "completed";
        payment.TransactionId = request.TransactionId ?? payment.TransactionId;
        payment.ProcessedAt = DateTime.UtcNow;
        payment.CompletedAt = DateTime.UtcNow;

        return MapToResponse(await _repository.UpdateAsync(payment));
    }

    public async Task<PaymentResponse> RefundPaymentAsync(int id, RefundPaymentRequest request)
    {
        var payment = await _repository.GetByIdAsync(id)
            ?? throw new ArgumentException("Paiement non trouvé");

        if (payment.Status != "completed")
            throw new InvalidOperationException("Seuls les paiements complétés peuvent être remboursés");

        decimal refundAmount = request.Amount ?? payment.Amount;
        if (refundAmount > payment.Amount)
            throw new ArgumentException("Le montant du remboursement ne peut pas dépasser le montant du paiement");

        payment.Status = "refunded";
        payment.Amount = refundAmount;

        return MapToResponse(await _repository.UpdateAsync(payment));
    }

    public async Task<bool> CancelPaymentAsync(int id)
    {
        var payment = await _repository.GetByIdAsync(id)
            ?? throw new ArgumentException("Paiement non trouvé");

        if (payment.Status is "completed" or "refunded")
            throw new InvalidOperationException("Les paiements complétés ou remboursés ne peuvent pas être annulés");

        payment.Status = "cancelled";
        await _repository.UpdateAsync(payment);
        return true;
    }

    public async Task<List<PaymentResponse>> GetPendingPaymentsAsync()
    {
        var payments = await _repository.GetPendingPaymentsAsync();
        return payments.Select(MapToResponse).ToList();
    }

    public async Task<List<PaymentResponse>> GetFailedPaymentsAsync()
    {
        var payments = await _repository.GetFailedPaymentsAsync();
        return payments.Select(MapToResponse).ToList();
    }

    // ─── Mapping helpers ─────────────────────────────────────────────────────

    private static string MapToNotchPayChannel(string? paymentMethod) => paymentMethod switch
    {
        "orange" => "cm.orange",
        _        => "cm.mtn",
    };

    /// <summary>
    /// Alerte administrateur si le paiement échoué ou expiré réglait un
    /// abonnement (voir <see cref="SubscriptionPaymentFailureAlerts"/>).
    /// N'échoue jamais.
    /// </summary>
    private async Task AlertSubscriptionFailureAsync(Payment payment)
    {
        if (_failureAlerts == null || payment.Id <= 0) return;
        await _failureAlerts.AlertIfSubscriptionAsync(payment.Id);
    }

    private static string? MapNotchPayStatus(string? notchpayStatus) => notchpayStatus?.ToLowerInvariant() switch
    {
        "complete" or "completed" or "success" or "successful" => "completed",
        "failed" or "failure" or "canceled" or "cancelled" or "rejected" => "failed",
        "pending" or "processing" or "initiated" => "pending",
        "expired" or "timeout" => "expired",
        _ => null
    };

    private static PaymentStatusResponse MapToStatusResponse(Payment p) => new()
    {
        Id = p.Id,
        PublicId = p.PublicId,
        NotchpayReference = p.NotchpayReference,
        Status = p.Status,
        Amount = p.Amount,
        Currency = p.Currency,
        Operator = p.Operator,
        PhoneNumber = p.PhoneNumber,
        InitiatedAt = p.InitiatedAt,
        CompletedAt = p.CompletedAt,
        ErrorMessage = p.ErrorMessage,
        ErrorCode = p.ErrorCode,
        // Nul si User/Order n'ont pas été chargés (Include) par l'appelant  ne
        // force jamais de requête supplémentaire ici (lazy loading désactivé).
        CustomerName = p.User != null ? $"{p.User.FirstName} {p.User.LastName}".Trim() : null,
        CustomerEmail = p.User?.Email ?? p.GuestEmail,
        OrderNumber = p.Order?.OrderNumber,
    };

    private static PaymentResponse MapToResponse(Payment p) => new()
    {
        Id = p.Id,
        PublicId = p.PublicId,
        OrderId = p.OrderId,
        UserId = p.UserId,
        Amount = p.Amount,
        Currency = p.Currency,
        Status = p.Status,
        PaymentMethod = p.PaymentMethod,
        TransactionId = p.TransactionId,
        NotchpayReference = p.NotchpayReference,
        PhoneNumber = p.PhoneNumber,
        Operator = p.Operator,
        Description = p.Description,
        FeeAmount = p.FeeAmount,
        InitiatedAt = p.InitiatedAt,
        ProcessedAt = p.ProcessedAt,
        CompletedAt = p.CompletedAt,
        ErrorMessage = p.ErrorMessage,
        ErrorCode = p.ErrorCode,
        RetryCount = p.RetryCount,
        NextRetryAt = p.NextRetryAt,
        CreatedAt = p.CreatedAt,
        UpdatedAt = p.UpdatedAt
    };
}
