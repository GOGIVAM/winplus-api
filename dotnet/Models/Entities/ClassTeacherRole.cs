using System.ComponentModel.DataAnnotations;

namespace Backend.Models.Entities;

/// <summary>
/// Rôle d'un enseignant dans une classe du mode École (08/12/2026, lot 4 étape 15b). L'enseignant doit être affilié
/// à l'établissement (lien accepté) et affecté à la classe (StudyGroupMember de rôle « teacher »).
/// <list type="bullet">
/// <item>« subject » : professeur d'une matière (<see cref="Subject"/>) : saisit les notes de cette matière dans la classe.</item>
/// <item>« head » : professeur principal (un par classe) : voit toutes les notes, les résultats et les bulletins de la
/// classe, justifie les absences. La publication reste au compte de l'établissement.</item>
/// </list>
/// Schéma : Migrations/SQL_ClassTeacherRoles.sql.
/// </summary>
public class ClassTeacherRole
{
    public int Id { get; set; }
    public int InstitutionId { get; set; }
    public int StudyGroupId { get; set; }
    public int TeacherId { get; set; }

    /// <summary>« subject » ou « head » (voir <see cref="ClassTeacherRoleKinds"/>).</summary>
    [MaxLength(20)]
    public string Role { get; set; } = ClassTeacherRoleKinds.Subject;

    /// <summary>Matière enseignée (rôle « subject ») ; NULL pour le professeur principal.</summary>
    [MaxLength(100)]
    public string? Subject { get; set; }

    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class ClassTeacherRoleKinds
{
    public const string Subject = "subject";
    public const string Head = "head";
}
