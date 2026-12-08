using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// Rôles des enseignants dans les classes du mode École (08/12/2026, lot 4 étape 15b), voir <see cref="ClassTeacherRole"/>
/// et <see cref="SchoolClassAccess"/>. S'appuie sur SQL_ClassTeacherRoles.
///
/// GET /api/institution/class-roles?groupId=   enseignants de la classe, matières (coefficients) et rôles actuels (établissement)
/// PUT /api/institution/class-roles?groupId=   définir le professeur principal et le professeur de chaque matière (établissement)
/// GET /api/institution/class-roles/mine       classes où l'enseignant connecté a un rôle, avec ses matières
/// </summary>
[ApiController]
[Route("api/institution/class-roles")]
[Authorize]
public class InstitutionClassRolesController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public InstitutionClassRolesController(ApplicationDbContext db) => _db = db;

    public record SubjectTeacher(string Subject, int? TeacherId);
    public record RolesRequest(int? HeadTeacherId, List<SubjectTeacher>? Subjects);

    /// <summary>Enseignants affectés à la classe et toujours affiliés à l'établissement.</summary>
    private async Task<List<(int Id, string Name)>> ClassTeachersAsync(int groupId, int iid)
    {
        var members = await _db.StudyGroupMembers.AsNoTracking()
            .Where(m => m.StudyGroupId == groupId && m.Role == InstitutionTeachersController.TeacherRole)
            .Select(m => m.UserId).ToListAsync();
        var affiliated = await _db.InstitutionTeacherLinks.AsNoTracking()
            .Where(l => l.InstitutionId == iid && members.Contains(l.TeacherId) && l.Status == "accepted")
            .Select(l => l.TeacherId).ToListAsync();
        var users = await _db.Users.AsNoTracking().Where(u => affiliated.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Email }).ToListAsync();
        return users.Select(u =>
        {
            var full = $"{u.FirstName} {u.LastName}".Trim();
            return (u.Id, string.IsNullOrWhiteSpace(full) ? u.Email : full);
        }).OrderBy(u => u.Item2).ToList();
    }

    private async Task<int?> InstitutionOfAsync(int groupId)
    {
        var access = await SchoolClassAccess.ForAsync(_db, User.GetUserId(), User.GetUserRole(), groupId);
        return access is { IsInstitution: true } ? access.InstitutionId : null;
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] int groupId)
    {
        if (await InstitutionOfAsync(groupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        var teachers = await ClassTeachersAsync(groupId, iid);
        var names = teachers.ToDictionary(t => t.Id, t => t.Name);
        var subjects = await _db.SubjectCoefficients.AsNoTracking().Where(c => c.StudyGroupId == groupId)
            .OrderBy(c => c.Subject).Select(c => c.Subject).ToListAsync();
        var roles = await _db.ClassTeacherRoles.AsNoTracking().Where(r => r.StudyGroupId == groupId).ToListAsync();
        var head = roles.FirstOrDefault(r => r.Role == ClassTeacherRoleKinds.Head);
        return Ok(new
        {
            data = new
            {
                teachers = teachers.Select(t => new { teacherId = t.Id, name = t.Name }),
                head = head != null && names.ContainsKey(head.TeacherId) ? new { teacherId = head.TeacherId, name = names[head.TeacherId] } : null,
                subjects = subjects.Select(s =>
                {
                    var r = roles.FirstOrDefault(x => x.Role == ClassTeacherRoleKinds.Subject && x.Subject == s && names.ContainsKey(x.TeacherId));
                    return new { subject = s, teacherId = r?.TeacherId, name = r != null ? names[r.TeacherId] : null };
                }),
            },
            success = true,
        });
    }

    [HttpPut]
    public async Task<IActionResult> Put([FromQuery] int groupId, [FromBody] RolesRequest req)
    {
        if (await InstitutionOfAsync(groupId) is not int iid) return NotFound(new { error = "Classe introuvable." });
        if (req == null) return BadRequest(new { error = "Requête invalide." });
        var teacherIds = (await ClassTeachersAsync(groupId, iid)).Select(t => t.Id).ToHashSet();
        var classSubjects = (await _db.SubjectCoefficients.AsNoTracking().Where(c => c.StudyGroupId == groupId)
            .Select(c => c.Subject).ToListAsync()).ToHashSet();

        if (req.HeadTeacherId is int h && !teacherIds.Contains(h))
            return BadRequest(new { error = "Cet enseignant n'est pas affecté à cette classe." });
        var wanted = (req.Subjects ?? new()).Where(x => x.TeacherId != null)
            .Select(x => new { Subject = (x.Subject ?? "").Trim(), TeacherId = x.TeacherId!.Value })
            .GroupBy(x => x.Subject).Select(g => g.Last()).ToList();
        if (wanted.Any(x => !classSubjects.Contains(x.Subject)))
            return BadRequest(new { error = "Une matière saisie n'appartient pas à la classe." });
        if (wanted.Any(x => !teacherIds.Contains(x.TeacherId)))
            return BadRequest(new { error = "Cet enseignant n'est pas affecté à cette classe." });

        var me = User.GetUserId();
        var now = DateTime.UtcNow;
        _db.ClassTeacherRoles.RemoveRange(await _db.ClassTeacherRoles.Where(r => r.StudyGroupId == groupId).ToListAsync());
        if (req.HeadTeacherId is int head)
            _db.ClassTeacherRoles.Add(new ClassTeacherRole { InstitutionId = iid, StudyGroupId = groupId, TeacherId = head,
                Role = ClassTeacherRoleKinds.Head, CreatedByUserId = me, CreatedAt = now });
        foreach (var x in wanted)
            _db.ClassTeacherRoles.Add(new ClassTeacherRole { InstitutionId = iid, StudyGroupId = groupId, TeacherId = x.TeacherId,
                Role = ClassTeacherRoleKinds.Subject, Subject = x.Subject, CreatedByUserId = me, CreatedAt = now });
        await _db.SaveChangesAsync();
        return Ok(new { data = new { head = req.HeadTeacherId, subjects = wanted.Count }, success = true });
    }

    /// <summary>Classes où l'enseignant connecté a un rôle (toujours affilié et affecté), avec ses matières.</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> Mine()
    {
        if (User.GetUserRole() != "teacher") return Ok(new { data = Array.Empty<object>(), success = true });
        var me = User.GetUserId();
        var groupIds = await _db.ClassTeacherRoles.AsNoTracking().Where(r => r.TeacherId == me)
            .Select(r => r.StudyGroupId).Distinct().ToListAsync();
        var result = new List<object>();
        foreach (var gid in groupIds)
        {
            var access = await SchoolClassAccess.ForAsync(_db, me, "teacher", gid);
            if (access == null) continue;
            var g = await _db.StudyGroups.AsNoTracking().Where(x => x.Id == gid)
                .Select(x => new { x.Name }).FirstOrDefaultAsync();
            var institution = await _db.Institutions.AsNoTracking().Where(i => i.Id == access.InstitutionId)
                .Select(i => i.Name).FirstOrDefaultAsync();
            result.Add(new
            {
                groupId = gid, groupName = g?.Name, institutionName = institution,
                isHead = access.IsHead, subjects = access.Subjects.OrderBy(s => s),
            });
        }
        return Ok(new { data = result, success = true });
    }
}
