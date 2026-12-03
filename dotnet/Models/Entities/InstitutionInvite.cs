using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Invitation nominative d'un élève par son établissement (03/12/2026, étape 1.2 du chantier des trois modes).
/// L'import d'élèves crée une invitation pour chaque élève qui n'a pas encore de compte WinPlus (souvent sans
/// e-mail) : l'établissement distribue le code imprimé ; l'élève, puis son parent, créent leur compte et
/// saisissent le code (POST /api/institution-invites/claim). L'élève est alors rattaché (consentement donné par
/// la saisie), placé dans sa classe et reçoit une place de licence ; le parent est relié à l'enfant.
/// Aucun compte n'est créé par l'établissement : la connexion reste celle de chacun.
/// </summary>
public class InstitutionInvite : IHasPublicId
{
    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();

    public int InstitutionId { get; set; }

    /// <summary>Code personnel (alphabet de Utils/JoinCodes, 8 caractères), unique.</summary>
    [MaxLength(16)]
    public string Code { get; set; } = string.Empty;

    [MaxLength(150)]
    public string StudentName { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? Level { get; set; }

    /// <summary>Classe, session ou groupe (selon le mode) : nom du groupe de l'établissement où placer l'élève.</summary>
    [MaxLength(150)]
    public string? GroupName { get; set; }

    [MaxLength(50)]
    public string? Matricule { get; set; }

    [MaxLength(150)]
    public string? ParentName { get; set; }

    [MaxLength(30)]
    public string? ParentPhone { get; set; }

    public int? StudentUserId { get; set; }
    public DateTime? StudentClaimedAt { get; set; }
    public int? ParentUserId { get; set; }
    public DateTime? ParentClaimedAt { get; set; }

    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;

    public Institution? Institution { get; set; }
}
