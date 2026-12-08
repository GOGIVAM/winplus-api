using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Année scolaire d'un établissement (07/12/2026, lot 4 étape 15a). Fondation de l'item 15 : notes, bulletins
/// et séances se rattachent à une année. Schéma posé par Migrations/SQL_SchoolYears.sql.
/// <para>Au plus une année <see cref="SchoolYearStatuses.Active"/> par établissement (index unique partiel).
/// Les <see cref="GradingPeriod"/> portent le libellé d'année (<c>SchoolYear</c>) qui correspond à
/// <see cref="Label"/>.</para>
/// </summary>
public class SchoolYear : IHasPublicId
{
    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();

    public int InstitutionId { get; set; }

    /// <summary>Libellé de l'année, ex. « 2026-2027 ».</summary>
    [MaxLength(9)]
    public string Label { get; set; } = string.Empty;

    public DateTime? StartsOn { get; set; }
    public DateTime? EndsOn { get; set; }

    /// <summary>« upcoming », « active » ou « archived » (voir <see cref="SchoolYearStatuses"/>).</summary>
    [MaxLength(20)]
    public string Status { get; set; } = SchoolYearStatuses.Active;

    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
}

/// <summary>Statuts d'une année scolaire.</summary>
public static class SchoolYearStatuses
{
    /// <summary>Année préparée mais pas encore en cours.</summary>
    public const string Upcoming = "upcoming";
    /// <summary>Année en cours (une seule par établissement).</summary>
    public const string Active = "active";
    /// <summary>Année terminée, conservée en lecture.</summary>
    public const string Archived = "archived";
    public static readonly string[] All = { Upcoming, Active, Archived };
}
