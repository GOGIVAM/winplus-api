using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// Années scolaires d'un établissement (07/12/2026, lot 4 étape 15a, volet serveur) : lister, créer, activer,
/// archiver. L'année active est le contexte par défaut des notes (13b) et des bulletins.
///
/// GET  /api/institution/school-years              années de l'établissement
/// POST /api/institution/school-years              créer une année (option : l'activer tout de suite)
/// PUT  /api/institution/school-years/{id}/activate  activer une année (archive l'active précédente)
/// PUT  /api/institution/school-years/{id}/archive   archiver une année
///
/// Réservé au compte de l'établissement.
/// </summary>
[ApiController]
[Route("api/institution/school-years")]
[Authorize]
public class InstitutionSchoolYearsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public InstitutionSchoolYearsController(ApplicationDbContext db) => _db = db;

    public record CreateYearRequest(string Label, DateTime? StartsOn, DateTime? EndsOn, bool Activate = false);

    /// <summary>Établissement du compte connecté (rôle « institution » seulement).</summary>
    private async Task<int?> MyInstitutionAsync()
    {
        if (User.GetUserRole() != "institution") return null;
        var me = User.GetUserId();
        var iid = await _db.Users.AsNoTracking().Where(u => u.Id == me).Select(u => u.InstitutionId).FirstOrDefaultAsync();
        return iid == 0 ? null : iid;
    }

    private static object Dto(SchoolYear y) => new { y.Id, y.PublicId, y.Label, y.Status, y.StartsOn, y.EndsOn };

    [HttpGet]
    public async Task<IActionResult> List()
    {
        if (await MyInstitutionAsync() is not int iid) return Forbid();
        var rows = await _db.SchoolYears.AsNoTracking()
            .Where(y => y.InstitutionId == iid && !y.IsDeleted)
            .OrderByDescending(y => y.Label).Select(y => Dto(y)).ToListAsync();
        return Ok(new { data = rows, success = true });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateYearRequest req)
    {
        if (await MyInstitutionAsync() is not int iid) return Forbid();
        var label = (req.Label ?? "").Trim();
        if (label.Length is 0 or > 9) return BadRequest(new { error = "Libellé d'année requis (max 9 caractères, ex. 2026-2027)." });
        if (await _db.SchoolYears.AnyAsync(y => y.InstitutionId == iid && y.Label == label && !y.IsDeleted))
            return Conflict(new { error = "Cette année existe déjà." });

        var me = User.GetUserId();
        var now = DateTime.UtcNow;
        await using var tx = await _db.Database.BeginTransactionAsync();
        var year = new SchoolYear
        {
            InstitutionId = iid, Label = label, CreatedByUserId = me, CreatedAt = now,
            StartsOn = req.StartsOn, EndsOn = req.EndsOn,
            Status = req.Activate ? SchoolYearStatuses.Active : SchoolYearStatuses.Upcoming,
        };
        if (req.Activate)
        {
            // Une seule active : archiver l'active précédente d'abord (transaction, pour ne pas violer l'index unique).
            var current = await _db.SchoolYears.Where(y => y.InstitutionId == iid && y.Status == SchoolYearStatuses.Active && !y.IsDeleted).ToListAsync();
            foreach (var c in current) { c.Status = SchoolYearStatuses.Archived; c.UpdatedAt = now; }
            await _db.SaveChangesAsync();
        }
        _db.SchoolYears.Add(year);
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { data = Dto(year), success = true });
    }

    private async Task<SchoolYear?> MineAsync(string idRef, int iid)
    {
        if (await HttpContext.ResolveRefAsync(idRef, db => db.SchoolYears) is not { } id) return null;
        return await _db.SchoolYears.FirstOrDefaultAsync(y => y.Id == id && y.InstitutionId == iid && !y.IsDeleted);
    }

    [HttpPut("{id:entityref}/activate")]
    public async Task<IActionResult> Activate([FromRoute(Name = "id")] string idRef)
    {
        if (await MyInstitutionAsync() is not int iid) return Forbid();
        var year = await MineAsync(idRef, iid);
        if (year == null) return NotFound(new { error = "Année introuvable." });
        if (year.Status == SchoolYearStatuses.Active) return Ok(new { data = Dto(year), success = true });

        var now = DateTime.UtcNow;
        await using var tx = await _db.Database.BeginTransactionAsync();
        // Archiver l'active précédente AVANT d'activer la nouvelle (contrainte « une seule active » en base).
        var current = await _db.SchoolYears.Where(y => y.InstitutionId == iid && y.Status == SchoolYearStatuses.Active && !y.IsDeleted && y.Id != year.Id).ToListAsync();
        foreach (var c in current) { c.Status = SchoolYearStatuses.Archived; c.UpdatedAt = now; }
        await _db.SaveChangesAsync();
        year.Status = SchoolYearStatuses.Active;
        year.UpdatedAt = now;
        await _db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(new { data = Dto(year), success = true });
    }

    [HttpPut("{id:entityref}/archive")]
    public async Task<IActionResult> Archive([FromRoute(Name = "id")] string idRef)
    {
        if (await MyInstitutionAsync() is not int iid) return Forbid();
        var year = await MineAsync(idRef, iid);
        if (year == null) return NotFound(new { error = "Année introuvable." });
        year.Status = SchoolYearStatuses.Archived;
        year.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { data = Dto(year), success = true });
    }
}
