using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Séance d'un groupe d'établissement à une date précise (03/12/2026, lot 2 du chantier des trois modes) : séance
/// d'un groupe de tutorat, cours d'une prépa ou d'une classe. Porte l'appel (<see cref="ClassAttendance"/>) et le
/// compte rendu envoyé aux parents. Modèle commun aux trois modes : l'appel de l'école (lot 4) s'appuie dessus,
/// éventuellement à partir d'un créneau de l'emploi du temps (<see cref="TimetableSlotId"/>).
/// </summary>
public class ClassSession : IHasPublicId
{
    public int Id { get; set; }
    public Guid PublicId { get; set; } = Guid.NewGuid();

    public int InstitutionId { get; set; }
    public int StudyGroupId { get; set; }

    /// <summary>Début de la séance (UTC).</summary>
    public DateTime StartsAt { get; set; }
    public int DurationMinutes { get; set; } = 60;

    /// <summary>Thème prévu (« Fractions », « Révision du BEPC »…).</summary>
    [MaxLength(200)]
    public string? Topic { get; set; }

    /// <summary>Créneau de l'emploi du temps d'où vient la séance (école), facultatif.</summary>
    public int? TimetableSlotId { get; set; }

    /// <summary>Compte rendu : ce qui a été vu (étape 7).</summary>
    [MaxLength(4000)]
    public string? Report { get; set; }

    /// <summary>Travail donné pour la prochaine fois (étape 7).</summary>
    [MaxLength(2000)]
    public string? HomeworkText { get; set; }

    /// <summary>Compte rendu envoyé aux parents (une seule fois).</summary>
    public DateTime? ReportSentAt { get; set; }

    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }

    public StudyGroup? StudyGroup { get; set; }
    public ICollection<ClassAttendance> Attendance { get; set; } = new List<ClassAttendance>();
}

/// <summary>Présence d'un élève à une séance : present, late, absent ou excused (absence justifiée).</summary>
public class ClassAttendance
{
    public int Id { get; set; }
    public int ClassSessionId { get; set; }
    public int StudentId { get; set; }

    [MaxLength(20)]
    public string Status { get; set; } = AttendanceStatuses.Present;

    /// <summary>Observation sur l'élève pour cette séance (reprise dans le compte rendu à ses parents).</summary>
    [MaxLength(500)]
    public string? Note { get; set; }

    public int RecordedByUserId { get; set; }
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Parents prévenus de l'absence (une seule fois par séance).</summary>
    public DateTime? ParentsNotifiedAt { get; set; }

    /// <summary>Absence justifiée a posteriori (lot 4, étape 14) ; null = non justifiée.</summary>
    public DateTime? JustifiedAt { get; set; }

    /// <summary>Motif de la justification, saisi par l'établissement (facultatif).</summary>
    [MaxLength(300)]
    public string? JustificationReason { get; set; }

    /// <summary>Auteur de la justification.</summary>
    public int? JustifiedByUserId { get; set; }

    public ClassSession? Session { get; set; }
}

public static class AttendanceStatuses
{
    public const string Present = "present";
    public const string Late = "late";
    public const string Absent = "absent";
    public const string Excused = "excused";
    public static readonly string[] All = { Present, Late, Absent, Excused };
}
