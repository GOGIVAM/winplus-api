namespace Backend.Models.Entities;

/// <summary>
/// Ligne du CV d'un tuteur (07/12/2026) : diplôme ou formation, expérience, certification.
/// Affichée sur sa fiche publique du catalogue des tuteurs pour montrer son parcours.
/// Table "TutorCvEntries" (SQL_TutorCv.sql).
/// </summary>
public class TutorCvEntry
{
    public int Id { get; set; }
    public int TutorProfileId { get; set; }

    /// <summary>education, experience ou certification (<see cref="TutorCvKinds"/>).</summary>
    public string Kind { get; set; } = TutorCvKinds.Education;

    /// <summary>Diplôme, intitulé du poste ou de la certification.</summary>
    public required string Title { get; set; }

    /// <summary>Établissement, employeur ou organisme.</summary>
    public string? Organization { get; set; }

    public string? Location { get; set; }
    public int? StartYear { get; set; }

    /// <summary>Null avec <see cref="IsCurrent"/> : en cours.</summary>
    public int? EndYear { get; set; }
    public bool IsCurrent { get; set; }

    public string? Description { get; set; }
    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public TutorProfile? TutorProfile { get; set; }
}

public static class TutorCvKinds
{
    public const string Education = "education";
    public const string Experience = "experience";
    public const string Certification = "certification";
    public static readonly string[] All = { Education, Experience, Certification };
}
