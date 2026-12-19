namespace Backend.Models.Entities;

/// <summary>
/// Rapport régulier du tuteur (14/12/2026) : le parent choisit une fréquence (14 ou 30 jours) et
/// ParentCourseFollowService crée la demande de rapport toute seule à chaque échéance, si aucune
/// n'est déjà en attente. Un seul réglage par parent, enfant et tuteur.
/// </summary>
public class ParentReportSchedule
{
    public int Id { get; set; }
    public int ParentId { get; set; }
    public int ChildId { get; set; }
    public int TutorUserId { get; set; }
    /// <summary>14 (toutes les deux semaines) ou 30 (chaque mois).</summary>
    public int FrequencyDays { get; set; }
    public DateTime NextRunAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastRunAt { get; set; }

    public User? Parent { get; set; }
    public User? Child { get; set; }
    public User? Tutor { get; set; }
}

public static class ParentReportScheduleFrequencies
{
    public static readonly int[] Allowed = { 14, 30 };
}
