using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Adresse à laquelle WinPlus n'écrit plus : le fournisseur a signalé une erreur
/// définitive ou une plainte. Une ligne par adresse, en minuscules.
/// </summary>
public class EmailSuppression
{
    public int Id { get; set; }

    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    /// <summary>bounce | complaint.</summary>
    [MaxLength(20)]
    public string Reason { get; set; } = "bounce";

    /// <summary>resend | ses.</summary>
    [MaxLength(20)]
    public string Provider { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
