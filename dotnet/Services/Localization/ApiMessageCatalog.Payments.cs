namespace Backend.Services.Localization;

public static partial class ApiMessageCatalog
{
    /// <summary>Panier, commandes, paiements, portefeuille, retraits, abonnements, codes promo.</summary>
    private static void RegisterPayments()
    {
        // ── Panier ───────────────────────────────────────────────────────────
        Add("cart.auth_or_device_required", "Connectez-vous pour continuer.", "Log in to continue.",
            "Authentication required or DeviceId must be provided", "Invalid request: no userId or deviceId");
        Add("cart.cleared", "Panier vidé.", "Cart cleared.", "Cart cleared successfully");
        Add("cart.data_required", "Le panier envoyé est vide.", "Cart data is required.");
        Add("cart.item_not_found", "Article introuvable dans le panier.", "Cart item not found.");
        Add("cart.add_failed", "L'article n'a pas pu être ajouté au panier.", "The item could not be added to the cart.", "Failed to add item to cart");
        Add("cart.item_id_invalid", "Article invalide.", "Invalid item.", "Invalid item ID format", "Invalid subject ID");
        Add("cart.empty", "Votre panier est vide. Ajoutez des articles avant de commander.", "Your cart is empty. Add items before ordering.", "Cart is empty");
        Add("cart.no_subject", "Aucun sujet fourni.", "No paper provided.");
        AddPattern("cart.subject_id_not_found", "Épreuve {0} introuvable.", "Paper {0} not found.", "Subject {0} not found");
        AddPattern("cart.course_id_not_found", "Formation {0} introuvable.", "Course {0} not found.");
        AddPattern("cart.course_unpublished", "La formation « {0} » n'est pas publiée et ne peut pas être ajoutée au panier.",
            "The course “{0}” is not published and cannot be added to the cart.");

        // ── Codes promo ──────────────────────────────────────────────────────
        Add("promo.required", "Saisissez un code promo.", "Enter a promo code.", "Promo code is required");
        Add("promo.applied", "Code promo appliqué.", "Promo code applied.", "Code promo appliqué avec succès", "Promo code applied successfully");
        Add("promo.removed", "Code promo retiré du panier.", "Promo code removed from the cart.");
        Add("promo.apply_failed", "Le code promo n'a pas pu être appliqué.", "The promo code could not be applied.", "Failed to apply promo code");
        Add("promo.created", "Code promo créé.", "Promo code created.", "Promo code created successfully");
        Add("promo.not_found", "Code promo introuvable.", "Promo code not found.");
        Add("promo.disabled", "Code promo désactivé.", "Promo code disabled.");
        AddPattern("promo.already_exists", "Le code promo « {0} » existe déjà.", "The promo code “{0}” already exists.", "Promo code '{0}' already exists");
        Add("promo.scope_invalid", "Cibles invalides : catalog, courses, subscriptions, token_topup, institution_license.",
            "Invalid targets: catalog, courses, subscriptions, token_topup, institution_license.");
        Add("promo.kind_invalid", "Nature d'offre invalide.", "Invalid offer type.");
        Add("promo.duration_invalid", "Durée de remise invalide (first_payment, all_periods, n_periods).", "Invalid discount duration (first_payment, all_periods, n_periods).");
        Add("promo.trial_days_required", "Indiquez la durée de l'essai en jours.", "Enter the trial length in days.");
        Add("promo.periods_required", "Indiquez le nombre de périodes remisées.", "Enter the number of discounted periods.");
        Add("promo.amount_positive", "Une remise en montant doit être positive.", "A fixed discount must be positive.");
        Add("promo.percent_range", "Une remise en pourcentage est comprise entre 0 et 100.", "A percentage discount must be between 0 and 100.");
        Add("promo.eligibility_invalid", "Éligibilité invalide.", "Invalid eligibility.");

        // ── Commandes et remboursements ──────────────────────────────────────
        Add("order.not_found", "Commande introuvable.", "Order not found.", "Commande non trouvée");
        AddPattern("order.id_not_found", "Commande {0} introuvable.", "Order {0} not found.");
        Add("order.number_required", "Le numéro de commande est obligatoire.", "The order number is required.", "Order number is required");
        Add("order.payment_method_required", "Le moyen de paiement est obligatoire.", "The payment method is required.", "Payment method is required");
        Add("order.status_required", "Le statut est obligatoire.", "The status is required.", "Status is required");
        Add("order.not_yours", "Accès refusé : cette commande ne vous appartient pas.", "Access denied: this order is not yours.");
        Add("order.refund_only_completed", "Seules les commandes complétées peuvent faire l'objet d'un remboursement.", "Only completed orders can be refunded.");
        Add("order.topup_not_refundable",
            "Une recharge de portefeuille ne fait pas l'objet d'un remboursement : le montant est disponible sur ton solde et peut être retiré.",
            "A wallet top-up cannot be refunded: the amount is available in your balance and can be withdrawn.");
        Add("order.cancelled_no_payment", "Cette commande a été annulée : aucun nouveau paiement ne peut être lancé. Pour racheter ce contenu, passe une nouvelle commande.",
            "This order was cancelled: no new payment can be started. To buy this content again, place a new order.");
        Add("order.balance_payment_in_progress", "Un autre paiement sur votre solde est en cours de traitement. Réessayez dans un instant.",
            "Another payment from your balance is being processed. Try again in a moment.");
        AddPattern("order.refund_not_pending", "Cette commande n'est plus en attente de remboursement (statut actuel : {0}).",
            "This order is no longer awaiting a refund (current status: {0}).");

        // ── Paiements ────────────────────────────────────────────────────────
        Add("payment.not_found", "Paiement introuvable.", "Payment not found.", "Paiement non trouvé");
        Add("payment.not_found_for_order", "Paiement introuvable pour cette commande.", "No payment found for this order.", "Paiement non trouvé pour cette commande");
        Add("payment.initiation_failed", "Le paiement n'a pas pu être lancé. Réessayez dans un instant.", "The payment could not be started. Try again in a moment.",
            "Erreur lors de l'initiation du paiement");
        Add("payment.service_unavailable", "Service de paiement temporairement indisponible. Réessayez dans quelques instants.",
            "The payment service is temporarily unavailable. Try again in a few moments.",
            "Service de paiement indisponible");
        AddVariant("payment.service_unavailable", "Service de paiement temporairement indisponible. Réessaie dans quelques instants.",
            "The payment service is temporarily unavailable. Try again in a few moments.");
        Add("payment.rate_limited", "Trop de tentatives de paiement. Veuillez réessayer dans 10 minutes.", "Too many payment attempts. Please try again in 10 minutes.");
        Add("payment.max_attempts", "Nombre maximum de tentatives atteint.", "Maximum number of attempts reached.");
        Add("payment.mobile_money_refused", "Le paiement Mobile Money a été refusé. Vérifie le numéro et réessaie.",
            "The Mobile Money payment was declined. Check the number and try again.");
        Add("payment.refund_exceeds", "Le montant du remboursement ne peut pas dépasser le montant du paiement.", "The refund amount cannot exceed the payment amount.");
        Add("payment.cancel_not_allowed", "Les paiements complétés ou remboursés ne peuvent pas être annulés.", "Completed or refunded payments cannot be cancelled.");
        Add("payment.refund_only_completed", "Seuls les paiements complétés peuvent être remboursés.", "Only completed payments can be refunded.");
        Add("payment.confirm_only_pending", "Seuls les paiements en attente peuvent être confirmés.", "Only pending payments can be confirmed.");
        Add("payment.retry_only_failed", "Seuls les paiements échoués ou expirés peuvent être réessayés.", "Only failed or expired payments can be retried.");
        Add("payment.webhook_payload_invalid", "Payload invalide.", "Invalid payload.");
        Add("payment.webhook_signature_invalid", "Signature invalide.", "Invalid signature.");
        Add("payment.webhook_transaction_missing", "Transaction manquante dans le payload.", "Transaction missing from the payload.");
        Add("payment.webhook_error", "Erreur traitement webhook.", "Webhook processing error.");
        Add("payment.simulated_already_decided", "Ce paiement a déjà été confirmé ou refusé.", "This payment has already been confirmed or declined.");
        Add("payment.simulated_not_yours", "Ce paiement n'est pas le vôtre.", "This payment is not yours.");
        Add("payment.simulated_not_found", "Paiement simulé introuvable (le service a peut-être redémarré).", "Simulated payment not found (the service may have restarted).");

        // ── Portefeuille et recharges ────────────────────────────────────────
        Add("wallet.topup_not_eligible", "La recharge du portefeuille est réservée aux comptes professeur, parent et institution.",
            "Wallet top-ups are reserved for teacher, parent and institution accounts.");
        Add("wallet.topup_account_blocked", "Ce compte ne peut pas être rechargé (compte suspendu ou supprimé).", "This account cannot be topped up (suspended or deleted account).");
        Add("wallet.amount_integer", "Le montant doit être un nombre entier de FCFA.", "The amount must be a whole number of FCFA.");
        Add("wallet.amount_positive_integer", "Le montant doit être un nombre entier de FCFA strictement positif.", "The amount must be a whole number of FCFA greater than zero.");
        AddPattern("wallet.topup_below_minimum", "Le montant minimum de recharge est de {0} FCFA.", "The minimum top-up amount is {0} FCFA.");
        AddPattern("wallet.topup_above_provider_limit", "Montant supérieur à la limite de NotchPay ({0} FCFA).", "Amount above the NotchPay limit ({0} FCFA).");
        Add("wallet.phone_invalid", "Numéro Mobile Money invalide : 9 chiffres commençant par 6.", "Invalid Mobile Money number: 9 digits starting with 6.",
            "Numéro Mobile Money invalide : 9 chiffres commençant par 6 (ex. 6XXXXXXXX).");
        Add("wallet.operator_invalid", "Opérateur invalide : choisis MTN MoMo ou Orange Money.", "Invalid operator: choose MTN MoMo or Orange Money.");
        Add("wallet.concurrent_operation", "Une autre opération sur ton solde est en cours. Réessaie dans un instant.",
            "Another operation on your balance is in progress. Try again in a moment.");
        AddVariant("wallet.concurrent_operation", "Opération concurrente en cours sur ce portefeuille. Réessaie.",
            "Another operation on this wallet is in progress. Try again.");
        Add("wallet.debit_amount_invalid", "Montant de débit invalide.", "Invalid debit amount.");
        Add("wallet.debit_individual_only", "Un débit porte toujours sur un portefeuille individuel.", "A debit always applies to an individual wallet.");
        Add("wallet.entry_amount_zero", "Une écriture de portefeuille porte un montant non nul.", "A wallet entry must have a non-zero amount.");
        AddPattern("wallet.entry_not_found_after_conflict", "Écriture {0} introuvable après conflit d'unicité.", "Entry {0} not found after a uniqueness conflict.");
        Add("wallet.credit_beneficiary_not_found", "Bénéficiaire introuvable.", "Beneficiary not found.");
        Add("wallet.credit_account_suspended", "Ce compte est suspendu : aucun crédit ne peut lui être attribué.", "This account is suspended: it cannot receive a credit.");
        Add("wallet.credit_key_reused", "Cette clé d'idempotence a déjà servi pour un autre crédit.", "This idempotency key was already used for another credit.");
        Add("wallet.credit_key_invalid", "Clé d'idempotence manquante ou invalide.", "Missing or invalid idempotency key.");
        Add("wallet.credit_reason_required", "Le motif du crédit est obligatoire.", "The reason for the credit is required.");
        Add("wallet.credit_role_not_allowed", "Seuls les comptes professeur et parent disposent d'un portefeuille créditable.", "Only teacher and parent accounts have a wallet that can be credited.");

        // ── Retraits ─────────────────────────────────────────────────────────
        Add("withdrawal.not_found", "Retrait introuvable.", "Withdrawal not found.");
        AddPattern("withdrawal.below_minimum", "Le montant minimum de retrait est de {0} FCFA.", "The minimum withdrawal amount is {0} FCFA.");
        Add("withdrawal.account_blocked", "Ce compte ne peut pas effectuer de retrait (compte suspendu ou supprimé).", "This account cannot withdraw (suspended or deleted account).");
        Add("withdrawal.already_processed", "Ce retrait a déjà été traité.", "This withdrawal has already been processed.");
        Add("withdrawal.already_closed", "Cette demande est déjà clôturée.", "This request is already closed.");
        Add("withdrawal.reason_required", "Le motif est obligatoire.", "The reason is required.");
        Add("withdrawal.anomaly_pending", "Anomalie en cours sur cette demande : vérification manuelle requise avant toute action.",
            "An anomaly is open on this request: a manual check is required before any action.");
        Add("withdrawal.rescue_only_failed", "Seule une demande en échec peut faire l'objet d'une action de secours.", "Only a failed request can be handled by a recovery action.");

        // ── Abonnements ──────────────────────────────────────────────────────
        Add("subscription.none", "Aucun abonnement en cours.", "No active subscription.");
        Add("subscription.account_not_eligible", "Ce compte ne souscrit pas d'abonnement (les établissements passent par une licence).",
            "This account cannot subscribe (schools use a licence).");
        Add("subscription.plan_unpublished", "Ce plan n'a pas de version publiée.", "This plan has no published version.");
        Add("subscription.period_not_offered", "Cette période n'est pas proposée pour ce plan.", "This billing period is not offered for this plan.");
        Add("subscription.free_plan", "Le plan gratuit ne se souscrit pas : c'est l'état par défaut de votre compte.", "The free plan cannot be purchased: it is your account's default state.");
        AddPattern("subscription.plan_audience", "Le plan {0} est réservé au public « {1} ».", "The {0} plan is reserved for “{1}” accounts.");
        Add("subscription.plan_not_found", "Plan introuvable ou retiré de la vente.", "Plan not found or no longer on sale.");
        Add("subscription.period_invalid", "Période invalide (monthly, quarterly ou yearly).", "Invalid billing period (monthly, quarterly or yearly).");
        Add("subscription.payment_error", "Le paiement de l'abonnement n'a pas abouti. Réessayez dans un instant.", "The subscription payment did not complete. Try again in a moment.",
            "Erreur lors du paiement de l'abonnement");
        Add("subscription.phone_required", "Numéro Mobile Money requis.", "A Mobile Money number is required.");
        Add("subscription.method_invalid", "Moyen de paiement invalide (balance ou mobile_money).", "Invalid payment method (balance or mobile_money).");
        AddPattern("subscription.cancelled_until", "Résilié : vous gardez l'accès jusqu'au {0}, sans remboursement de la période en cours.",
            "Cancelled: you keep access until {0}, with no refund for the current period.");
    }
}
