using Backend.Data;
using Backend.Extensions;
using Backend.Services;
using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// Vérification des établissements créés par inscription autonome (03/12/2026).
///
/// GET  /api/admin/institutions/unverified        établissements à vérifier (les plus récents d'abord)
/// POST /api/admin/institutions/{id}/verify       marquer vérifié (apparaît alors dans le réseau et les comparaisons)
///
/// Un établissement non vérifié fonctionne déjà pour son compte ; la vérification le rend visible des autres
/// et retire la mention « non vérifié ». Le compte est prévenu.
/// </summary>
[ApiController]
[Route("api/admin/institutions")]
[Authorize(Policy = "AdminOnly")]
public class AdminInstitutionVerificationController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly INtfyService _ntfy;
    private readonly ILogger<AdminInstitutionVerificationController> _logger;

    public AdminInstitutionVerificationController(ApplicationDbContext db, INtfyService ntfy,
        ILogger<AdminInstitutionVerificationController> logger)
    {
        _db = db;
        _ntfy = ntfy;
        _logger = logger;
    }

    [HttpGet("unverified")]
    public async Task<IActionResult> Unverified()
    {
        var rows = await _db.Institutions.AsNoTracking()
            .Where(i => !i.IsDeleted && i.VerifiedAt == null)
            .OrderByDescending(i => i.CreatedAt)
            .Take(200)
            .Select(i => new
            {
                i.Id, i.PublicId, i.Name, i.City, i.Phone, i.Email, i.Type, i.Mode, i.StudentsEstimate, i.CreatedAt,
                i.CreatedByUserId,
                account = _db.Users.Where(u => u.Id == i.CreatedByUserId).Select(u => new { u.Id, u.Email, u.FirstName, u.LastName }).FirstOrDefault(),
            })
            .ToListAsync();
        return Ok(new
        {
            data = rows.Select(r => new
            {
                r.Id, r.PublicId, r.Name, r.City, r.Phone, r.Email, r.Type,
                mode = InstitutionModes.Effective(r.Mode, r.Type), r.StudentsEstimate, r.CreatedAt, r.account,
            }),
            success = true,
        });
    }

    [HttpPost("{id:entityref}/verify")]
    public async Task<IActionResult> Verify([FromRoute(Name = "id")] string idRef)
    {
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Institutions) is not { } id) return NotFound();
        var inst = await _db.Institutions.FirstOrDefaultAsync(i => i.Id == id && !i.IsDeleted);
        if (inst == null) return NotFound();
        if (inst.VerifiedAt == null)
        {
            inst.VerifiedAt = DateTime.UtcNow;
            inst.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            _logger.LogInformation("Institution {InstitutionId} verified by admin {AdminId}", inst.Id, User.GetUserId());
            var accounts = await _db.Users.AsNoTracking()
                .Where(u => u.InstitutionId == inst.Id && !u.IsDeleted && u.Role == "institution")
                .Select(u => u.Id).ToListAsync();
            foreach (var uid in accounts)
            {
                try
                {
                    await _ntfy.PublishLocalizedAsync(_db, $"winplus-user-{uid}",
                        new("Établissement vérifié", "School verified"),
                        new($"{inst.Name} est vérifié par l'équipe WinPlus : il apparaît désormais dans le réseau WinPlus.",
                            $"{inst.Name} has been verified by the WinPlus team: it now appears in the WinPlus network."),
                        priority: "default", userId: uid, type: "InstitutionVerified",
                        relatedEntityType: "Institution", relatedEntityId: inst.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Institution verified notification failed for user {UserId}", uid);
                }
            }
        }
        return Ok(new { data = new { inst.Id, verified = true, inst.VerifiedAt }, success = true });
    }
}
