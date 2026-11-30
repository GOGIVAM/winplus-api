using Backend.Data;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Qui peut être ajouté à un groupe de discussion (décision de Georges, audit des accès du 30/11) : seulement
/// une personne déjà en relation avec celui qui ajoute. Auparavant, n'importe quel compte (identifiants
/// entiers devinables) pouvait être mis dans un groupe et recevoir ses messages, sans aucun lien préalable.
///
/// Relations retenues :
/// <list type="bullet">
///   <item>lien parent-enfant ou professeur-élève accepté ;</item>
///   <item>même classe : le professeur et ses élèves, deux élèves d'une même classe ;</item>
///   <item>même groupe d'étude, ou déjà ensemble dans un groupe de discussion ;</item>
///   <item>une conversation privée déjà échangée (dans un sens ou dans l'autre) ;</item>
///   <item>un établissement et les comptes qui lui sont rattachés.</item>
/// </list>
/// </summary>
public static class GroupMemberRelations
{
    private const string Accepted = "accepted";

    /// <summary>Parmi <paramref name="candidates"/>, ceux qui sont en relation avec <paramref name="me"/>.</summary>
    public static async Task<HashSet<int>> LinkedAmongAsync(ApplicationDbContext db, int me, IReadOnlyCollection<int> candidates)
    {
        var linked = new HashSet<int>();
        if (candidates.Count == 0) return linked;
        var ids = candidates.Where(c => c != me).Distinct().ToList();
        if (ids.Count == 0) return linked;

        linked.UnionWith(await db.ParentStudentLinks.AsNoTracking()
            .Where(l => l.Status == Accepted && ((l.ParentId == me && ids.Contains(l.StudentId)) || (l.StudentId == me && ids.Contains(l.ParentId))))
            .Select(l => l.ParentId == me ? l.StudentId : l.ParentId).ToListAsync());

        linked.UnionWith(await db.TeacherStudentLinks.AsNoTracking()
            .Where(l => l.Status == Accepted && ((l.TeacherId == me && ids.Contains(l.StudentId)) || (l.StudentId == me && ids.Contains(l.TeacherId))))
            .Select(l => l.TeacherId == me ? l.StudentId : l.TeacherId).ToListAsync());

        // Classes : celles que j'enseigne, et celles où je suis élève.
        var myClassIds = await db.TeacherClasses.AsNoTracking().Where(c => c.TeacherId == me).Select(c => c.Id)
            .Union(db.TeacherClassStudents.AsNoTracking().Where(s => s.StudentId == me).Select(s => s.TeacherClassId))
            .ToListAsync();
        if (myClassIds.Count > 0)
        {
            linked.UnionWith(await db.TeacherClassStudents.AsNoTracking()
                .Where(s => myClassIds.Contains(s.TeacherClassId) && ids.Contains(s.StudentId))
                .Select(s => s.StudentId).ToListAsync());
            linked.UnionWith(await db.TeacherClasses.AsNoTracking()
                .Where(c => myClassIds.Contains(c.Id) && ids.Contains(c.TeacherId))
                .Select(c => c.TeacherId).ToListAsync());
        }

        var myStudyGroups = db.StudyGroupMembers.AsNoTracking().Where(m => m.UserId == me).Select(m => m.StudyGroupId);
        linked.UnionWith(await db.StudyGroupMembers.AsNoTracking()
            .Where(m => myStudyGroups.Contains(m.StudyGroupId) && ids.Contains(m.UserId))
            .Select(m => m.UserId).ToListAsync());

        var myChatGroups = db.ChatGroupMembers.AsNoTracking().Where(m => m.UserId == me).Select(m => m.ChatGroupId);
        linked.UnionWith(await db.ChatGroupMembers.AsNoTracking()
            .Where(m => myChatGroups.Contains(m.ChatGroupId) && ids.Contains(m.UserId))
            .Select(m => m.UserId).ToListAsync());

        linked.UnionWith(await db.DirectMessages.AsNoTracking()
            .Where(d => (d.FromUserId == me && ids.Contains(d.ToUserId)) || (d.ToUserId == me && ids.Contains(d.FromUserId)))
            .Select(d => d.FromUserId == me ? d.ToUserId : d.FromUserId).Distinct().ToListAsync());

        // Établissement : son compte et les comptes qui lui sont rattachés.
        var mine = await db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => new { u.Role, u.InstitutionId }).FirstOrDefaultAsync();
        if (mine?.InstitutionId != null)
        {
            var instId = mine.InstitutionId.Value;
            var myIsInstitution = string.Equals(mine.Role, "institution", StringComparison.OrdinalIgnoreCase);
            linked.UnionWith(await db.Users.AsNoTracking()
                .Where(u => ids.Contains(u.Id) && u.InstitutionId == instId && (myIsInstitution || u.Role == "institution"))
                .Select(u => u.Id).ToListAsync());
        }

        linked.IntersectWith(ids);
        return linked;
    }
}
