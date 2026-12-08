using Backend.Controllers;
using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Droits sur une classe du mode École (08/12/2026, lot 4 étape 15b) : qui peut lire et saisir les notes, voir les
/// résultats et les bulletins, justifier les absences.
/// <list type="bullet">
/// <item>Compte de l'établissement propriétaire : tout.</item>
/// <item>Professeur principal (rôle « head ») : lit toutes les notes, les résultats et les bulletins, justifie les
/// absences ; saisit les notes de ses propres matières seulement.</item>
/// <item>Professeur d'une matière (rôle « subject ») : lit et saisit les notes de ses matières.</item>
/// </list>
/// Un enseignant n'a de droit que s'il est encore affilié (lien accepté) et affecté à la classe : une révocation
/// ou un retrait de la classe coupe l'accès sans attendre qu'on efface ses rôles.
/// </summary>
public static class SchoolClassAccess
{
    public sealed record Access(int InstitutionId, bool IsInstitution, bool IsHead, IReadOnlySet<string> Subjects)
    {
        /// <summary>Lit toutes les matières, les résultats, les bulletins et le registre des absences.</summary>
        public bool ReadsAll => IsInstitution || IsHead;

        /// <summary>Peut lire ou saisir la matière.</summary>
        public bool Writes(string subject) => IsInstitution || Subjects.Contains(subject);

        /// <summary>A au moins un droit sur les notes de la classe.</summary>
        public bool Any => ReadsAll || Subjects.Count > 0;
    }

    /// <summary>Droits du compte connecté sur la classe, ou null s'il n'en a aucun.</summary>
    public static async Task<Access?> ForAsync(ApplicationDbContext db, int userId, string? role, int groupId)
    {
        var ownerInstitution = await db.StudyGroups.AsNoTracking()
            .Where(g => g.Id == groupId && g.IsActive)
            .Select(g => g.Owner != null ? g.Owner.InstitutionId : null).FirstOrDefaultAsync();
        if (ownerInstitution is not int iid) return null;

        if (role == "institution")
        {
            var mine = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.InstitutionId).FirstOrDefaultAsync();
            return mine == iid ? new Access(iid, true, false, new HashSet<string>()) : null;
        }
        if (role != "teacher") return null;

        var affiliated = await db.InstitutionTeacherLinks.AsNoTracking()
            .AnyAsync(l => l.InstitutionId == iid && l.TeacherId == userId && l.Status == "accepted");
        var assigned = affiliated && await db.StudyGroupMembers.AsNoTracking()
            .AnyAsync(m => m.StudyGroupId == groupId && m.UserId == userId && m.Role == InstitutionTeachersController.TeacherRole);
        if (!assigned) return null;

        var roles = await db.ClassTeacherRoles.AsNoTracking()
            .Where(r => r.StudyGroupId == groupId && r.TeacherId == userId && r.InstitutionId == iid)
            .Select(r => new { r.Role, r.Subject }).ToListAsync();
        var head = roles.Any(r => r.Role == ClassTeacherRoleKinds.Head);
        var subjects = roles.Where(r => r.Role == ClassTeacherRoleKinds.Subject && r.Subject != null)
            .Select(r => r.Subject!).ToHashSet();
        var access = new Access(iid, false, head, subjects);
        return access.Any ? access : null;
    }
}
