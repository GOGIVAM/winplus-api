using Backend.Data;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// Adresses bloquées après une erreur définitive ou une plainte.
/// GET    /api/admin/emails/suppressions       liste paginée, recherche par adresse
/// DELETE /api/admin/emails/suppressions/{id}  débloque une adresse
/// </summary>
[ApiController]
[Route("api/admin/emails/suppressions")]
[Authorize(Policy = "AdminOnly")]
public class AdminEmailSuppressionsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IAdminAuditService _audit;

    public AdminEmailSuppressionsController(ApplicationDbContext db, IAdminAuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var query = _db.EmailSuppressions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = EmailSuppressionService.Normalize(search);
            query = query.Where(s => s.Email.Contains(term));
        }
        var total = await query.CountAsync();
        var items = await query.OrderByDescending(s => s.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new { s.Id, s.Email, s.Reason, s.Provider, s.CreatedAt }).ToListAsync();
        return Ok(new { success = true, data = new { items, total, page, pageSize } });
    }

    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Remove(int id)
    {
        var row = await _db.EmailSuppressions.FindAsync(id);
        if (row == null) return NotFound(new { error = "Adresse introuvable." });
        _db.EmailSuppressions.Remove(row);
        this.AuditAdd(_audit, AdminAuditActions.EmailSuppressionRemoved, "EmailSuppression", id, row.Email, before: new { row.Reason, row.Provider });
        await _db.SaveChangesAsync();
        return Ok(new { success = true });
    }
}
