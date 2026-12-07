using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Concours blanc d'un cours de prépa (lot 3 étape 10) : plusieurs épreuves à coefficient, une note sur 20 par
/// épreuve et une moyenne pondérée, un classement et une admissibilité simulée (nombre de places, seuil, note
/// éliminatoire). Une épreuve se passe en ligne (examen blanc existant, <see cref="InstitutionMockExam"/>) ou sur
/// copie papier (notes saisies par l'établissement). Schéma : Migrations/SQL_PrepaMockContests.sql.
/// </summary>
public class PrepaMockContest : IHasPublicId
{
    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();

    public int InstitutionId { get; set; }
    public int CreatedByUserId { get; set; }

    [MaxLength(200)]
    public string Title { get; set; } = string.Empty;

    /// <summary>Sessions concernées (StudyGroups de l'établissement), séparées par des virgules.</summary>
    [MaxLength(500)]
    public string GroupIds { get; set; } = string.Empty;

    /// <summary>Nombre de places simulées : seuls les N premiers sont admissibles ; null = sans limite.</summary>
    public int? AdmitCount { get; set; }

    /// <summary>Moyenne minimale (sur 20) pour être admissible ; null = aucune.</summary>
    public decimal? PassMark { get; set; }

    /// <summary>Note éliminatoire (sur 20) : en dessous, à une épreuve, le candidat n'est pas admissible ; null = aucune.</summary>
    public decimal? EliminatoryMark { get; set; }

    public DateTime? ResultsPublishedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<PrepaMockContestPaper> Papers { get; set; } = new();

    public List<int> GroupIdList() =>
        GroupIds.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => int.TryParse(x, out var v) ? v : 0).Where(v => v > 0).Distinct().ToList();
}

/// <summary>Épreuve d'un concours blanc : matière, coefficient, barème ; en ligne si <see cref="MockExamId"/>.</summary>
public class PrepaMockContestPaper
{
    public int Id { get; set; }
    public int ContestId { get; set; }

    /// <summary>Matière (choisie dans le sélecteur des matières des clients).</summary>
    [MaxLength(100)]
    public string Subject { get; set; } = string.Empty;

    public decimal Coefficient { get; set; } = 1;

    /// <summary>Barème des notes saisies (copie notée sur 20, 40, 100…) ; ramené sur 20.</summary>
    public decimal MaxMark { get; set; } = 20;

    /// <summary>Examen blanc en ligne qui fournit la note (son pourcentage ramené sur 20) ; null = copie papier.</summary>
    public int? MockExamId { get; set; }

    public int SortOrder { get; set; }

    public PrepaMockContest? Contest { get; set; }
    public List<PrepaMockContestMark> Marks { get; set; } = new();
}

/// <summary>Note saisie d'un candidat à une épreuve (copie papier, ou correction d'une note en ligne).</summary>
public class PrepaMockContestMark
{
    public int Id { get; set; }
    public int PaperId { get; set; }
    public int StudentId { get; set; }

    /// <summary>Note sur le barème de l'épreuve ; null avec <see cref="Absent"/> = absent.</summary>
    public decimal? Mark { get; set; }

    public bool Absent { get; set; }
    public int EnteredByUserId { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public PrepaMockContestPaper? Paper { get; set; }
}
