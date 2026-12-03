using Backend.Data;
using Backend.Extensions;
using Backend.Services;
using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Backend.Controllers;

/// <summary>
/// Invitations nominatives d'élèves (03/12/2026, étape 1.2 du chantier des trois modes).
///
/// POST   /api/institution-invites/claim      l'élève ou le parent connecté saisit son code
/// GET    /api/institution/invites            codes de l'établissement (à imprimer et distribuer)
/// DELETE /api/institution/invites/{id}       retirer un code pas encore utilisé par l'élève
///
/// Les invitations sont créées par l'import d'élèves (InstitutionStudentsController) pour chaque élève sans
/// compte WinPlus. Voir Services/InstitutionEnrollment.cs.
/// </summary>
[ApiController]
[Authorize]
public class InstitutionInvitesController : ControllerBase
{
    /// <summary>Codes faux tolérés par compte et par heure, contre la recherche de codes au hasard.</summary>
    public const int MaxFailedClaimsPerHour = 10;

    private readonly ApplicationDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly ILogger<InstitutionInvitesController> _logger;

    public InstitutionInvitesController(ApplicationDbContext db, IMemoryCache cache, ILogger<InstitutionInvitesController> logger)
    {
        _db = db;
        _cache = cache;
        _logger = logger;
    }

    public record ClaimRequest(string? Code);

    [HttpPost("api/institution-invites/claim")]
    public async Task<IActionResult> Claim([FromBody] ClaimRequest req)
    {
        var me = User.GetUserId();
        var role = User.GetUserRole();
        if (role is not ("student" or "parent"))
            return StatusCode(403, new { success = false, error = "Seuls un élève ou un parent peuvent saisir un code d'établissement." });

        var key = $"invite-claim-failures:{me}";
        var failures = _cache.TryGetValue<int>(key, out var f) ? f : 0;
        if (failures >= MaxFailedClaimsPerHour)
            return StatusCode(429, new { success = false, error = "Trop de codes incorrects. Réessayez dans une heure." });

        var result = await InstitutionEnrollment.ClaimAsync(_db, HttpContext.RequestServices, me, role, req.Code);
        switch (result.Outcome)
        {
            case "not_found":
                _cache.Set(key, failures + 1, TimeSpan.FromHours(1));
                return NotFound(new { success = false, error = "Code inconnu. Vérifiez-le auprès de votre établissement." });
            case "already_used":
                return Conflict(new { success = false, error = "Ce code a déjà été utilisé par un autre compte." });
            case "role":
                return StatusCode(403, new { success = false, error = "Seuls un élève ou un parent peuvent saisir un code d'établissement." });
        }
        _logger.LogInformation("Institution invite claimed by {Role} {UserId}", role, me);
        return Ok(new
        {
            success = true,
            data = new
            {
                joinedAs = result.Outcome,
                institutionName = result.InstitutionName,
                groupName = result.GroupName,
                studentName = result.StudentName,
            },
        });
    }

    private async Task<int?> MyInstitutionIdAsync()
    {
        if (User.GetUserRole() != "institution") return null;
        var me = User.GetUserId();
        return await _db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.InstitutionId).FirstOrDefaultAsync();
    }

    [HttpGet("api/institution/invites")]
    public async Task<IActionResult> List([FromQuery] string? group = null)
    {
        if (await MyInstitutionIdAsync() is not { } institutionId) return Forbid();
        var q = _db.InstitutionInvites.AsNoTracking().Where(i => i.InstitutionId == institutionId && i.IsActive);
        if (!string.IsNullOrWhiteSpace(group))
        {
            var g = group.Trim().ToLower();
            q = q.Where(i => (i.GroupName ?? "").ToLower() == g);
        }
        var rows = await q.OrderBy(i => i.GroupName).ThenBy(i => i.StudentName).Take(5000)
            .Select(i => new
            {
                i.Id, i.PublicId, i.Code, i.StudentName, i.Level, i.GroupName, i.Matricule, i.ParentName, i.ParentPhone,
                studentJoined = i.StudentUserId != null, parentJoined = i.ParentUserId != null, i.CreatedAt,
            })
            .ToListAsync();
        return Ok(new { data = rows, total = rows.Count, joined = rows.Count(r => r.studentJoined), success = true });
    }

    [HttpDelete("api/institution/invites/{id:entityref}")]
    public async Task<IActionResult> Revoke([FromRoute(Name = "id")] string idRef)
    {
        if (await MyInstitutionIdAsync() is not { } institutionId) return Forbid();
        if (await HttpContext.ResolveRefAsync(idRef, db => db.InstitutionInvites) is not { } id) return NotFound();
        var invite = await _db.InstitutionInvites.FirstOrDefaultAsync(i => i.Id == id && i.InstitutionId == institutionId && i.IsActive);
        if (invite == null) return NotFound(new { success = false, error = "Invitation introuvable." });
        if (invite.StudentUserId != null)
            return Conflict(new { success = false, error = "L'élève a déjà utilisé ce code : retirez-le plutôt de l'annuaire." });
        invite.IsActive = false;
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }
}
