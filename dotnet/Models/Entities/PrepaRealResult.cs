using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Résultat réel d'un candidat de prépa à l'examen visé par sa session (lot 3 étape 11) : admis, échoué ou
/// absent, avec une mention facultative. Saisi par l'établissement ; l'examen (code, concours du calendrier,
/// libellé) et l'année sont figés au moment de la saisie, pour que le taux d'une année ne bouge pas si la
/// session change ensuite d'examen. Un seul résultat par candidat et par session.
/// Schéma : Migrations/SQL_PrepaRealResults.sql.
/// </summary>
public class PrepaRealResult
{
    public const string Admitted = "admis";
    public const string Failed = "echoue";
    public const string Absent = "absent";
    public static readonly IReadOnlySet<string> Outcomes = new HashSet<string> { Admitted, Failed, Absent };

    public int Id { get; set; }
    public int InstitutionId { get; set; }

    /// <summary>Session de prépa (StudyGroup de l'établissement).</summary>
    public int GroupId { get; set; }
    public int StudentId { get; set; }

    /// <summary>Code de l'examen (Utils/PrepaExams.cs) au moment de la saisie.</summary>
    [MaxLength(20)]
    public string? ExamType { get; set; }

    /// <summary>Concours du calendrier (ConcoursEvents) au moment de la saisie ; sans clé étrangère.</summary>
    public int? ConcoursEventId { get; set; }

    [MaxLength(200)]
    public string ExamLabel { get; set; } = string.Empty;

    /// <summary>Année de l'examen (date de l'examen de la session, sinon année de la saisie).</summary>
    public int Year { get; set; }

    /// <summary>admis, echoue ou absent (<see cref="Outcomes"/>).</summary>
    [MaxLength(12)]
    public string Outcome { get; set; } = Admitted;

    /// <summary>Mention ou rang obtenu, en texte libre court ; null = aucune.</summary>
    [MaxLength(60)]
    public string? Mention { get; set; }

    public int EnteredByUserId { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Choix de l'établissement sur la publication de son taux de réussite (lot 3 étape 11). Sans ligne, rien
/// n'est publié. Même publié, un taux n'apparaît qu'à partir de
/// <see cref="Backend.Services.PrepaSuccessRate.MinPresented"/> candidats présents.
/// </summary>
public class PrepaResultSettings
{
    public int InstitutionId { get; set; }
    public bool PublishSuccessRate { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
