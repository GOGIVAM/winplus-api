using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Backend.Models.Entities;

public class ForumPost : IHasPublicId
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    /// <summary>Identifiant public (plan UUID, lot 3a) : exposé à la place de l'entier, clé entière inchangée.</summary>
    public Guid PublicId { get; set; } = Guid.NewGuid();

    [Required]
    [ForeignKey("Thread")]
    public int ThreadId { get; set; }

    [Required]
    [ForeignKey("User")]
    public int UserId { get; set; }

    [Required]
    public string Content { get; set; } = string.Empty;

    public int Upvotes { get; set; } = 0;

    public bool IsAccepted { get; set; } = false;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public bool IsDeleted { get; set; } = false;

    public bool IsHidden { get; set; } = false;

    // Navigation properties
    public virtual ForumThread? Thread { get; set; }

    public virtual User? User { get; set; }

    public virtual ICollection<ForumVote> Votes { get; set; } = new List<ForumVote>();
}
