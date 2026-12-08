using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Frais d'une session de prépa (lot 3 étape 12, décisions de Georges du 07/12/2026) : un montant total découpé en
/// une ou plusieurs tranches datées. Un seul échéancier par session (StudyGroup de l'établissement).
/// Schéma : Migrations/SQL_PrepaFees.sql.
/// </summary>
public class PrepaFeeSchedule
{
    public int Id { get; set; }
    public int InstitutionId { get; set; }
    public int GroupId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<PrepaFeeInstallment> Installments { get; set; } = new();
}

/// <summary>Tranche d'un échéancier : libellé, montant entier en FCFA, date limite.</summary>
public class PrepaFeeInstallment
{
    public int Id { get; set; }
    public int ScheduleId { get; set; }

    [MaxLength(100)]
    public string Label { get; set; } = string.Empty;

    public decimal AmountXaf { get; set; }

    /// <summary>Date limite (jour, UTC).</summary>
    public DateTime DueDate { get; set; }

    public int SortOrder { get; set; }
    public PrepaFeeSchedule? Schedule { get; set; }
}

/// <summary>
/// Paiement des frais d'un candidat. En ligne (Mobile Money NotchPay, référence « PFEE- », payé par le candidat ou
/// un parent relié) : crédité au portefeuille de l'établissement une fois confirmé, sans commission (0 %). Hors
/// ligne (espèces, Mobile Money direct, autre) : seulement noté par l'établissement, aucun argent ne transite.
/// Les paiements s'imputent sur les tranches dans l'ordre des dates.
/// </summary>
public class PrepaFeePayment : IHasPublicId
{
    public const string Online = "online";
    public static readonly IReadOnlySet<string> OfflineMethods = new HashSet<string> { "cash", "momo_direct", "other" };

    public const string Pending = "pending";
    public const string Paid = "paid";
    public const string Failed = "failed";
    public const string Refunded = "refunded";

    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();
    public int InstitutionId { get; set; }
    public int ScheduleId { get; set; }
    public int GroupId { get; set; }
    public int StudentId { get; set; }

    public decimal AmountXaf { get; set; }

    /// <summary>online, cash, momo_direct ou other.</summary>
    [MaxLength(20)]
    public string Method { get; set; } = Online;

    /// <summary>pending, paid, failed, refunded.</summary>
    [MaxLength(20)]
    public string Status { get; set; } = Pending;

    /// <summary>Compte qui a payé en ligne (le candidat ou un parent).</summary>
    public int? PayerUserId { get; set; }

    /// <summary>Numéro Mobile Money du paiement en ligne (237XXXXXXXXX), destinataire d'un remboursement.</summary>
    [MaxLength(20)]
    public string? Phone { get; set; }

    [MaxLength(100)]
    public string? NotchpayReference { get; set; }

    [MaxLength(300)]
    public string? Note { get; set; }

    /// <summary>Compte de l'établissement qui a noté un paiement hors ligne.</summary>
    public int? RecordedByUserId { get; set; }

    public DateTime? PaidAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Retrait (transfert NotchPay) qui rembourse ce paiement en ligne.</summary>
    public int? RefundWithdrawalId { get; set; }
    public DateTime? RefundedAt { get; set; }

    [MaxLength(300)]
    public string? RefundReason { get; set; }
}

/// <summary>
/// Sortie d'argent des frais encaissés (règle 17.14 assouplie le 07/12/2026) : retrait vers le Mobile Money de
/// l'établissement ou remboursement d'un paiement en ligne. Chaque sortie est un retrait ordinaire
/// (<see cref="Withdrawal"/>, transfert NotchPay) sur le portefeuille de l'établissement, plafonné par les frais
/// encaissés en ligne moins les sorties déjà faites (un retrait en échec ne compte pas).
/// </summary>
public class PrepaFeePayout
{
    public const string KindPayout = "payout";
    public const string KindRefund = "refund";

    public int Id { get; set; }
    public int InstitutionId { get; set; }
    public int WithdrawalId { get; set; }

    [MaxLength(10)]
    public string Kind { get; set; } = KindPayout;

    /// <summary>Paiement remboursé (Kind = refund).</summary>
    public int? PaymentId { get; set; }

    public decimal AmountXaf { get; set; }
    public int RequestedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Rappel déjà envoyé (une fois par tranche, par candidat et par sorte : « soon » avant, « late » après).</summary>
public class PrepaFeeReminder
{
    public int Id { get; set; }
    public int InstallmentId { get; set; }
    public int StudentId { get; set; }

    [MaxLength(10)]
    public string Kind { get; set; } = "soon";

    public DateTime SentAt { get; set; } = DateTime.UtcNow;
}
