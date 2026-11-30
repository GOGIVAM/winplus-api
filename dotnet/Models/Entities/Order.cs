namespace Backend.Models.Entities;

/// <summary>
/// Order entity - represents a purchase transaction
/// </summary>
public class Order : IHasPublicId
{
    public int Id { get; set; }

    /// <summary>Identifiant public (plan UUID, lot 2a) : exposé aux clients à la place de l'entier.</summary>
    public Guid PublicId { get; set; } = Guid.NewGuid();
    
    public int? UserId { get; set; }

    public string? GuestEmail { get; set; }

    public string? GuestName { get; set; }

    public required string OrderNumber { get; set; }
    
    public decimal TotalAmount { get; set; }
    
    public string Status { get; set; } = "Pending"; // Pending, Completed, Failed, Refunded
    
    public string? PaymentMethod { get; set; }
    
    public string? TransactionId { get; set; }
    
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    
    public DateTime OrderDate { get; set; } = DateTime.UtcNow;
    
    public DateTime? CompletedDate { get; set; }

    /// <summary>
    /// Derniere modification. La colonne "updated_at" existe bien dans la table
    /// orders (schema : TIMESTAMP DEFAULT CURRENT_TIMESTAMP) mais n'etait pas
    /// mappee ici, d'ou l'erreur de compilation CS1061 sur
    /// OrdersController.RequestRefund.
    ///
    /// Nullable a dessein : les fichiers de schema du depot divergent sur cette
    /// colonne, et une ligne heritee a NULL ferait echouer la lecture d'un
    /// DateTime non nullable a l'execution.
    /// </summary>
    public DateTime? UpdatedAt { get; set; }
    
    public string? Notes { get; set; }

    public decimal DiscountAmount { get; set; } = 0;

    public bool IsDeleted { get; set; } = false;

    /// <summary>
    /// Code d'affiliation capturé côté frontend (?ref=CODE, localStorage) au
    /// moment de la commande  la fenêtre d'attribution ne peut plus être
    /// vérifiée une fois le paiement confirmé (webhook async, sans contexte
    /// requête d'origine), donc le code doit être figé ici dès la création.
    /// Voir AffiliateService.RecordCommissionForOrderAsync.
    /// </summary>
    public string? ReferralCode { get; set; }

    /// <summary>
    /// Code promo validé au panier et porté jusqu'à la commande (Module 34).
    /// <see cref="TotalAmount"/> est déjà net de la remise dès la création
    /// (revalidée côté serveur, jamais reprise d'un montant client) ; ce champ
    /// ne sert qu'à rattacher l'usage du code à la commande et décompter son
    /// quota à la confirmation du paiement, jamais avant (décision §5.5.O).
    /// </summary>
    public string? PromoCode { get; set; }

    /// <summary>
    /// Lot 10.3 : source d'acquisition au moment de la commande (gclid, utm,
    /// consentement). Envoyée par le web, ou reprise de la dernière source
    /// connue du compte. Jamais renvoyée par l'API.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public MarketingAttribution? Attribution { get; set; }

    // Navigation properties
    public User? User { get; set; }

    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();

    public ICollection<Payment> Payments { get; set; } = new List<Payment>();

    /// <summary>
    /// Écarts entre le prix vu au panier et le prix serveur facturé, constatés
    /// à la création de la commande (passe de clôture du lot 0). Non persisté :
    /// renseigné uniquement sur la réponse de création, vide à la relecture.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public List<OrderPriceAdjustment> PriceAdjustments { get; set; } = new();
}

/// <summary>Contenu dont le prix a changé entre le panier et la commande.</summary>
public class OrderPriceAdjustment
{
    public int? SubjectId { get; set; }
    /// <summary>B1 (achat de formation) : renseigné à la place de SubjectId pour une formation.</summary>
    public int? CourseId { get; set; }
    public string? Title { get; set; }
    public decimal OldPrice { get; set; }
    public decimal NewPrice { get; set; }
}
