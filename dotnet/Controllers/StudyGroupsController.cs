using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;

namespace Backend.Controllers;

public class CreateStudyGroupRequest
{
    public string? Name { get; set; }
    public string? Subject { get; set; }
    public string? Description { get; set; }
}

public class JoinStudyGroupRequest
{
    public string? Code { get; set; }
}

/// <summary>
/// Groupes d'étude collaboratifs (S7-2).
/// GET    /api/study-groups/me
/// GET    /api/study-groups/{id}
/// GET    /api/study-groups/{id}/leaderboard
/// POST   /api/study-groups
/// POST   /api/study-groups/join
/// DELETE /api/study-groups/{id}/leave
/// </summary>
[ApiController]
[Route("api/study-groups")]
[Authorize]
public class StudyGroupsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<StudyGroupsController> _logger;

    public StudyGroupsController(ApplicationDbContext db, ILogger<StudyGroupsController> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>Groupes dont l'utilisateur est membre, avec effectif réel.</summary>
    [HttpGet("me")]
    public async Task<IActionResult> GetMine()
    {
        try
        {
            var userId = User.GetUserId();

            var lignes = await _db.StudyGroupMembers
                .AsNoTracking()
                .Where(m => m.UserId == userId && m.StudyGroup != null && m.StudyGroup.IsActive)
                .OrderByDescending(m => m.StudyGroup!.LastActivityAt ?? m.StudyGroup.CreatedAt)
                .Select(m => new
                {
                    m.StudyGroup!.ExamType, m.StudyGroup.ExamDate, m.StudyGroup.ConcoursEventId,
                    id             = m.StudyGroupId,
                    publicId       = m.StudyGroup.PublicId,
                    name           = m.StudyGroup!.Name,
                    subject        = m.StudyGroup.Subject,
                    description    = m.StudyGroup.Description,
                    joinCode       = m.StudyGroup.JoinCode,
                    role           = m.Role,
                    isOwner        = m.StudyGroup.OwnerId == userId,
                    memberCount    = _db.StudyGroupMembers.Count(x => x.StudyGroupId == m.StudyGroupId),
                    createdAt      = m.StudyGroup.CreatedAt,
                    lastActivityAt = m.StudyGroup.LastActivityAt
                })
                .ToListAsync();

            // Examen visé par la session (prépa, lot 3 étape 9) : compte à rebours pour le candidat.
            var concoursIds = lignes.Where(l => l.ConcoursEventId != null).Select(l => l.ConcoursEventId!.Value).Distinct().ToList();
            var concours = await _db.ConcoursEvents.AsNoTracking().Where(c => concoursIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => $"{c.Name} {c.Year}");
            var groups = lignes.Select(l => new
            {
                l.id, l.publicId, l.name, l.subject, l.description, l.joinCode, l.role, l.isOwner, l.memberCount,
                l.createdAt, l.lastActivityAt,
                exam = InstitutionMobileController.ExamenDe(l.ExamType, l.ExamDate, l.ConcoursEventId, concours),
            });

            return Ok(new { data = groups, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing study groups");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Détail d'un groupe : membres réels et leur niveau.</summary>
    [HttpGet("{id:entityref}")]
    public async Task<IActionResult> GetOne([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.StudyGroups) is not { } id) return NotFound();
        try
        {
            var userId = User.GetUserId();

            var isMember = await _db.StudyGroupMembers.AnyAsync(m => m.StudyGroupId == id && m.UserId == userId);
            if (!isMember)
                return StatusCode(403, new { success = false, error = "Vous n'êtes pas membre de ce groupe." });

            var group = await _db.StudyGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id);
            if (group == null) return NotFound(new { success = false, error = "Groupe introuvable." });

            var members = await _db.StudyGroupMembers
                .AsNoTracking()
                .Where(m => m.StudyGroupId == id)
                .OrderBy(m => m.JoinedAt)
                .Select(m => new
                {
                    userId    = m.UserId,
                    firstName = m.User!.FirstName,
                    lastName  = m.User.LastName,
                    level     = m.User.Level,
                    avatarUrl = m.User.AvatarUrl,
                    role      = m.Role,
                    joinedAt  = m.JoinedAt
                })
                .ToListAsync();

            return Ok(new
            {
                data = new
                {
                    id          = group.Id,
                    publicId    = group.PublicId,
                    name        = group.Name,
                    subject     = group.Subject,
                    description = group.Description,
                    joinCode    = group.JoinCode,
                    isOwner     = group.OwnerId == userId,
                    members
                },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting study group {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>
    /// Classement hebdomadaire réel du groupe (restait fictif après le lot 8,
    /// §16.3 du suivi) : classe les membres sur leur activité des 7 derniers
    /// jours, à partir de données déjà en base (quiz réussis, minutes
    /// étudiées) -- même fenêtre et mêmes tables que le calcul de série
    /// (streak) de UsersController, aucune nouvelle mesure à instrumenter.
    /// Points = (quiz réussis x 10) + minutes de session d'étude.
    /// </summary>
    [HttpGet("{id:entityref}/leaderboard")]
    public async Task<IActionResult> GetLeaderboard([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.StudyGroups) is not { } id) return NotFound();
        try
        {
            var userId = User.GetUserId();

            var isMember = await _db.StudyGroupMembers.AnyAsync(m => m.StudyGroupId == id && m.UserId == userId);
            if (!isMember)
                return StatusCode(403, new { success = false, error = "Vous n'êtes pas membre de ce groupe." });

            var since = DateTime.UtcNow.AddDays(-7);

            var members = await _db.StudyGroupMembers
                .AsNoTracking()
                // Dans une classe d'établissement, l'enseignant est membre du
                // groupe : il ne concourt pas avec les élèves.
                .Where(m => m.StudyGroupId == id && m.Role != InstitutionTeachersController.TeacherRole)
                .Select(m => new { m.UserId, m.User!.FirstName, m.User.LastName, m.User.AvatarUrl })
                .ToListAsync();
            var memberIds = members.Select(m => m.UserId).ToList();

            var quizPoints = await _db.QuizAttempts
                .Where(a => memberIds.Contains(a.UserId) && a.Passed && a.CompletedAt >= since)
                .GroupBy(a => a.UserId)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToListAsync();

            var studyMinutes = await _db.StudySessions
                .Where(s => memberIds.Contains(s.UserId) && s.CreatedAt >= since)
                .GroupBy(s => s.UserId)
                .Select(g => new { UserId = g.Key, Minutes = g.Sum(s => s.Duration) })
                .ToListAsync();

            var quizPointsByUser = quizPoints.ToDictionary(x => x.UserId, x => x.Count);
            var minutesByUser = studyMinutes.ToDictionary(x => x.UserId, x => x.Minutes);

            var ranking = members
                .Select(m =>
                {
                    var quizzesPassed = quizPointsByUser.GetValueOrDefault(m.UserId, 0);
                    var minutes = minutesByUser.GetValueOrDefault(m.UserId, 0);
                    return new
                    {
                        userId = m.UserId,
                        firstName = m.FirstName,
                        lastName = m.LastName,
                        avatarUrl = m.AvatarUrl,
                        quizzesPassed,
                        studyMinutes = minutes,
                        points = quizzesPassed * 10 + minutes
                    };
                })
                .OrderByDescending(x => x.points)
                .ThenByDescending(x => x.quizzesPassed)
                .ToList();

            return Ok(new
            {
                data = new { periodDays = 7, since, ranking },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error computing study group leaderboard {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateStudyGroupRequest request)
    {
        try
        {
            var name = (request.Name ?? "").Trim();
            if (name.Length < 3 || name.Length > 80)
                return BadRequest(new { success = false, error = "Le nom doit contenir entre 3 et 80 caractères." });

            // Limites des colonnes (Subject 100, Description 500) et caractère nul,
            // que PostgreSQL refuse : sans ce contrôle la sauvegarde échouait en 500.
            if ((request.Subject?.Trim().Length ?? 0) > 100)
                return BadRequest(new { success = false, error = "La matière ne peut pas dépasser 100 caractères." });
            if ((request.Description?.Trim().Length ?? 0) > 500)
                return BadRequest(new { success = false, error = "La description ne peut pas dépasser 500 caractères." });
            if (HasNul(name) || HasNul(request.Subject) || HasNul(request.Description))
                return BadRequest(new { success = false, error = "Le texte contient un caractère non autorisé." });

            var userId = User.GetUserId();

            // Lot 9.7b : droit groups.max_owned (élèves), appliqué côté serveur.
            var ent = await HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IEntitlementService>().GetAsync(userId);
            if (ent.Audience == Backend.Models.Entities.PlanAudiences.Student)
            {
                var owned = await _db.StudyGroups.CountAsync(g => g.OwnerId == userId && g.IsActive);
                if (!ent.AllowsOneMore(Backend.Services.Entitlements.EntitlementCatalog.GroupsMaxOwned, owned))
                    return StatusCode(403, new
                    {
                        success = false,
                        code = "groups_limit",
                        error = $"Votre plan permet de créer {ent.Int(Backend.Services.Entitlements.EntitlementCatalog.GroupsMaxOwned)} groupe(s) d'étude. Passez à un plan supérieur pour en créer davantage.",
                    });
            }

            var group = new StudyGroup
            {
                OwnerId        = userId,
                Name           = name,
                Subject        = string.IsNullOrWhiteSpace(request.Subject) ? null : request.Subject!.Trim(),
                Description    = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description!.Trim(),
                JoinCode       = await GenerateUniqueCodeAsync(),
                LastActivityAt = DateTime.UtcNow
            };

            // Groupe et membre propriétaire dans une seule sauvegarde : un échec
            // entre les deux laissait un groupe sans membre, compté dans la
            // limite groups.max_owned et invisible pour son propriétaire.
            group.Members.Add(new StudyGroupMember { UserId = userId, Role = "owner" });
            _db.StudyGroups.Add(group);
            await _db.SaveChangesAsync();

            return Ok(new
            {
                data = new
                {
                    id = group.Id, publicId = group.PublicId, name = group.Name, subject = group.Subject,
                    description = group.Description, joinCode = group.JoinCode,
                    isOwner = true, memberCount = 1, createdAt = group.CreatedAt
                },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating study group");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    [HttpPost("join")]
    public async Task<IActionResult> Join([FromBody] JoinStudyGroupRequest request)
    {
        try
        {
            var code = (request.Code ?? "").Trim().ToUpperInvariant();
            // Le code fait au plus 10 caractères (colonne JoinCode) et ne contient jamais de
            // caractère nul : les deux faisaient échouer la recherche en 500.
            if (code.Length < 4 || code.Length > 10 || HasNul(code))
                return BadRequest(new { success = false, error = "Code d'invitation invalide." });

            var userId = User.GetUserId();

            var group = await _db.StudyGroups.FirstOrDefaultAsync(g => g.JoinCode == code && g.IsActive);
            if (group == null)
                return NotFound(new { success = false, error = "Aucun groupe ne correspond à ce code." });

            var already = await _db.StudyGroupMembers
                .AnyAsync(m => m.StudyGroupId == group.Id && m.UserId == userId);
            if (already)
                return Ok(new { data = new { id = group.Id, publicId = group.PublicId, name = group.Name, alreadyMember = true }, success = true });

            _db.StudyGroupMembers.Add(new StudyGroupMember { StudyGroupId = group.Id, UserId = userId });
            group.LastActivityAt = DateTime.UtcNow;
            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Double envoi simultané : l'index unique (groupe, utilisateur)
                // a refusé le doublon, l'élève est bien déjà membre.
                if (await _db.StudyGroupMembers.AsNoTracking().AnyAsync(m => m.StudyGroupId == group.Id && m.UserId == userId))
                    return Ok(new { data = new { id = group.Id, publicId = group.PublicId, name = group.Name, alreadyMember = true }, success = true });
                throw;
            }

            var memberCount = await _db.StudyGroupMembers.CountAsync(m => m.StudyGroupId == group.Id);

            return Ok(new
            {
                data = new { id = group.Id, publicId = group.PublicId, name = group.Name, subject = group.Subject, memberCount, alreadyMember = false },
                success = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error joining study group");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    /// <summary>Quitter un groupe. Le propriétaire qui part archive le groupe.</summary>
    [HttpDelete("{id:entityref}/leave")]
    public async Task<IActionResult> Leave([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.StudyGroups) is not { } id) return NotFound();
        try
        {
            var userId = User.GetUserId();

            var member = await _db.StudyGroupMembers
                .FirstOrDefaultAsync(m => m.StudyGroupId == id && m.UserId == userId);
            if (member == null) return NoContent();

            _db.StudyGroupMembers.Remove(member);

            var group = await _db.StudyGroups.FirstOrDefaultAsync(g => g.Id == id);
            if (group != null && group.OwnerId == userId) group.IsActive = false;

            await _db.SaveChangesAsync();
            return NoContent();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error leaving study group {Id}", id);
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }

    private static bool HasNul(string? s) => s != null && s.Contains('\0');

    private Task<string> GenerateUniqueCodeAsync() => Backend.Utils.JoinCodes.GenerateUniqueAsync(_db);
}
