using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Période de notation du mode École (04/12/2026, lot 4 étape 13a) : une séquence ou un trimestre d'une année
/// scolaire. Schéma posé par Migrations/SQL_SchoolGrades.sql.
/// <para>
/// <see cref="StudyGroupId"/> NULL = période par défaut de l'établissement (ex. 6 séquences regroupées en 3
/// trimestres, officiel francophone) ; renseigné = période propre à une classe (ex. une section anglophone en
/// 3 terms). Une classe prend ses périodes propres si elles existent, sinon celles de l'établissement.
/// </para>
/// </summary>
public class GradingPeriod : IHasPublicId
{
    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();

    public int InstitutionId { get; set; }

    /// <summary>NULL = périodes par défaut de l'établissement ; renseigné = surcharge d'une classe.</summary>
    public int? StudyGroupId { get; set; }

    /// <summary>Année scolaire, ex. « 2026-2027 ».</summary>
    [MaxLength(9)]
    public string SchoolYear { get; set; } = string.Empty;

    /// <summary>Type de période : « sequence » ou « term » (voir <see cref="GradingPeriodKinds"/>).</summary>
    [MaxLength(20)]
    public string Kind { get; set; } = GradingPeriodKinds.Sequence;

    /// <summary>Libellé affiché, ex. « Séquence 1 », « Trimestre 1 ».</summary>
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>Ordre de la période dans l'année (1, 2, 3…).</summary>
    public int Ordinal { get; set; } = 1;

    /// <summary>Trimestre auquel appartient une séquence (facultatif).</summary>
    public int? ParentPeriodId { get; set; }

    public DateTime? StartsOn { get; set; }
    public DateTime? EndsOn { get; set; }

    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }

    public StudyGroup? StudyGroup { get; set; }
    public GradingPeriod? ParentPeriod { get; set; }
}

/// <summary>
/// Coefficient effectif d'une matière pour une classe (04/12/2026, lot 4 étape 13a). Pré-rempli depuis les
/// coefficients officiels par série (tenus en code, voir Utils/SchoolCoefficients.cs) puis ajustable par
/// l'établissement ; <see cref="Source"/> distingue « official » (pré-rempli) de « custom » (modifié).
/// </summary>
public class SubjectCoefficient : IHasPublicId
{
    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();

    public int InstitutionId { get; set; }
    public int StudyGroupId { get; set; }

    [MaxLength(100)]
    public string Subject { get; set; } = string.Empty;

    /// <summary>Coefficient (demi-coefficients possibles).</summary>
    public decimal Coefficient { get; set; } = 1m;

    /// <summary>« official » (pré-rempli par série) ou « custom » (modifié) — voir <see cref="CoefficientSources"/>.</summary>
    [MaxLength(20)]
    public string Source { get; set; } = CoefficientSources.Official;

    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public StudyGroup? StudyGroup { get; set; }
}

/// <summary>
/// Note d'une matière pour un élève sur une période (04/12/2026, lot 4 étape 13a). La moyenne trimestrielle et
/// le rang se calculent à la lecture à partir des notes et des coefficients, ils ne sont pas stockés.
/// </summary>
public class SequenceGrade : IHasPublicId
{
    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();

    public int GradingPeriodId { get; set; }
    public int StudentId { get; set; }

    [MaxLength(100)]
    public string Subject { get; set; } = string.Empty;

    /// <summary>Note sur 20 ; NULL = pas encore saisie.</summary>
    public decimal? Score { get; set; }

    public int GradedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public GradingPeriod? GradingPeriod { get; set; }
}

/// <summary>
/// Publication des résultats d'une classe pour une période (08/12/2026, lot 4 étape 13e) : tant qu'elle n'existe pas,
/// l'élève et ses parents voient leurs notes mais ni moyenne générale, ni rang, ni bulletin. Une période de
/// l'établissement est commune à plusieurs classes : la publication se fait donc par classe.
/// <see cref="GradingPeriodId"/> NULL = bilan annuel de <see cref="SchoolYear"/>. Schéma : SQL_SchoolReportPublications.
/// </summary>
public class SchoolReportPublication
{
    public int Id { get; set; }
    public int InstitutionId { get; set; }
    public int StudyGroupId { get; set; }

    [MaxLength(9)]
    public string SchoolYear { get; set; } = string.Empty;

    /// <summary>Séquence ou trimestre publié ; NULL = bilan annuel.</summary>
    public int? GradingPeriodId { get; set; }

    public int PublishedByUserId { get; set; }
    public DateTime PublishedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Types de période de notation.</summary>
public static class GradingPeriodKinds
{
    public const string Sequence = "sequence";
    public const string Term = "term";
    public static readonly string[] All = { Sequence, Term };
}

/// <summary>Origine d'un coefficient effectif.</summary>
public static class CoefficientSources
{
    /// <summary>Pré-rempli depuis les coefficients officiels de la série.</summary>
    public const string Official = "official";
    /// <summary>Modifié par l'établissement.</summary>
    public const string Custom = "custom";
    public static readonly string[] All = { Official, Custom };
}
