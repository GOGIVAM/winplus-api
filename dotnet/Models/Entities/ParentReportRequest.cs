namespace Backend.Models.Entities;

/// <summary>
/// Demande de rapport d'un parent au tuteur qui suit son enfant (14/12/2026).
/// Le tuteur la voit dans son tableau de bord et y répond par un rapport écrit, rangé dans
/// les rapports du parent (ParentReport, type « ALaDemande », émetteur « Tutor »).
/// Schéma : Migrations/SQL_ParentReportRequests.sql.
/// </summary>
public class ParentReportRequest
{
    public int Id { get; set; }
    public int ParentId { get; set; }
    public int ChildId { get; set; }
    /// <summary>Compte du tuteur (User.Id), pas le profil.</summary>
    public int TutorUserId { get; set; }
    /// <summary>Ce que le parent veut savoir (facultatif, 1000 caractères).</summary>
    public string? Message { get; set; }
    /// <summary>pending | answered | declined</summary>
    public string Status { get; set; } = ParentReportRequestStatuses.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? AnsweredAt { get; set; }
    /// <summary>Rapport écrit en réponse (ParentReports.Id).</summary>
    public int? ReportId { get; set; }
    /// <summary>Motif du tuteur s'il décline.</summary>
    public string? DeclineReason { get; set; }

    public User? Parent { get; set; }
    public User? Child { get; set; }
    public User? Tutor { get; set; }
}

public static class ParentReportRequestStatuses
{
    public const string Pending = "pending";
    public const string Answered = "answered";
    public const string Declined = "declined";
}
