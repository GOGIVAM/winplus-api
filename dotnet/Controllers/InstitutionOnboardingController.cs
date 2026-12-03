using Backend.Data;
using Backend.Extensions;
using Backend.Services;
using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// Espace institution, phase 2 (étape 7) : onboarding de l'établissement.
///
/// GET /api/institution/onboarding   profil actuel (rattachement, type, cycles…)
/// PUT /api/institution/onboarding   enregistrer le profil
///
/// Compte rattaché : le profil de l'établissement est mis à jour.
/// Compte non rattaché (inscription autonome, 03/12/2026) : le compte crée SON établissement, dans l'un des
/// trois modes (école, prépa, groupe de tutorat, voir Utils/InstitutionModes.cs), et y est rattaché tout de
/// suite ; l'établissement reste « non vérifié » jusqu'à la vérification de l'équipe WinPlus (alerte admin,
/// POST /api/admin/institutions/{id}/verify). Un établissement existant ne peut toujours pas être
/// « réclamé » : si un établissement du même nom existe déjà dans la même ville, la demande part à
/// l'équipe WinPlus comme avant, pour rattachement après contrôle.
/// </summary>
[ApiController]
[Route("api/institution/onboarding")]
[Authorize]
public class InstitutionOnboardingController : ControllerBase
{
    private static readonly string[] CycleValues = { "primaire", "secondaire", "superieur", "concours" };
    private static readonly string[] GoalValues = { "suivi", "examens", "devoirs", "parents", "enseignants", "orientation" };

    private readonly ApplicationDbContext _db;
    private readonly INtfyService _ntfy;
    private readonly ILogger<InstitutionOnboardingController> _logger;

    public InstitutionOnboardingController(ApplicationDbContext db, INtfyService ntfy, ILogger<InstitutionOnboardingController> logger)
    {
        _db = db;
        _ntfy = ntfy;
        _logger = logger;
    }

    public record OnboardingRequest(string Type, List<string>? Cycles, string? Subsystem, string? Teaching,
        int? StudentsEstimate, List<string>? Goals, string? Name, string? City, string? Phone, string? Mode = null);

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        if (User.GetUserRole() != "institution") return Forbid();
        var me = User.GetUserId();
        var institutionId = await _db.Users.Where(u => u.Id == me).Select(u => u.InstitutionId).FirstOrDefaultAsync();
        var inst = institutionId == null ? null : await _db.Institutions.AsNoTracking()
            .Where(i => i.Id == institutionId && !i.IsDeleted)
            .Select(i => new { i.Id, i.PublicId, i.Name, i.City, i.Type, i.Mode, i.Cycles, i.Subsystem, i.Teaching, i.StudentsEstimate, i.Goals, i.OnboardedAt, i.VerifiedAt })
            .FirstOrDefaultAsync();
        return Ok(new
        {
            data = new
            {
                attached = inst != null,
                institution = inst == null ? null : new
                {
                    inst.Id, inst.PublicId, inst.Name, inst.City, inst.Type,
                    mode = InstitutionModes.Effective(inst.Mode, inst.Type),
                    inst.Cycles, inst.Subsystem, inst.Teaching, inst.StudentsEstimate, inst.Goals, inst.OnboardedAt,
                    verified = inst.VerifiedAt != null,
                },
            },
            success = true,
        });
    }

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] OnboardingRequest req)
    {
        try
        {
            if (User.GetUserRole() != "institution") return Forbid();
            var me = User.GetUserId();
            if (!InstitutionModes.IsType(req.Type)) return BadRequest(new { error = "Type d'établissement invalide." });
            if (req.Mode != null && !InstitutionModes.IsMode(req.Mode)) return BadRequest(new { error = "Mode d'établissement invalide." });
            var mode = req.Mode ?? InstitutionModes.ModeOfType(req.Type);
            if (!InstitutionModes.TypesByMode[mode].Contains(req.Type))
                return BadRequest(new { error = "Ce type d'établissement ne correspond pas au mode choisi." });
            var cycles = (req.Cycles ?? new()).Where(c => CycleValues.Contains(c)).Distinct().ToList();
            if (cycles.Count == 0) return BadRequest(new { error = "Choisissez au moins un cycle." });
            var subsystem = req.Subsystem is "fr" or "en" or "bilingue" ? req.Subsystem : null;
            var teaching = req.Teaching is "general" or "technique" or "both" ? req.Teaching : null;
            var goals = (req.Goals ?? new()).Where(g => GoalValues.Contains(g)).Distinct().ToList();
            var estimate = req.StudentsEstimate is > 0 and < 100000 ? req.StudentsEstimate : null;

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == me);
            if (user == null) return NotFound();
            var inst = user.InstitutionId == null ? null : await _db.Institutions.FirstOrDefaultAsync(i => i.Id == user.InstitutionId && !i.IsDeleted);

            if (inst != null)
            {
                inst.Type = req.Type;
                inst.Mode = mode;
                inst.Cycles = string.Join(',', cycles);
                inst.Subsystem = subsystem;
                inst.Teaching = teaching;
                inst.StudentsEstimate = estimate;
                inst.Goals = string.Join(',', goals);
                if (!string.IsNullOrWhiteSpace(req.City)) inst.City = req.City.Trim();
                if (!string.IsNullOrWhiteSpace(req.Phone) && string.IsNullOrWhiteSpace(inst.Phone)) inst.Phone = req.Phone.Trim();
                inst.OnboardedAt ??= DateTime.UtcNow;
                inst.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync();
                return Ok(new { data = new { attached = true }, success = true });
            }

            var name = (req.Name ?? string.Empty).Trim();
            if (name.Length < 3) return BadRequest(new { error = "Indiquez le nom de votre établissement." });
            var city = (req.City ?? string.Empty).Trim();
            if (city.Length < 2) return BadRequest(new { error = "Indiquez la ville de votre établissement." });
            var phone = string.IsNullOrWhiteSpace(req.Phone) ? null : req.Phone.Trim();

            // Un établissement existant ne se réclame pas : même nom dans la même ville = demande à l'équipe.
            var nameKey = name.ToLower();
            var cityKey = city.ToLower();
            var exists = await _db.Institutions.AsNoTracking()
                .AnyAsync(i => !i.IsDeleted && i.Name.Trim().ToLower() == nameKey && (i.City ?? "").Trim().ToLower() == cityKey);
            if (exists)
            {
                var message = $"{name} ({city}) · {req.Type} · cycles : {string.Join(", ", cycles)}"
                    + (subsystem != null ? $" · {subsystem}" : "") + (estimate != null ? $" · ~{estimate} élèves" : "")
                    + $" · compte {user.Email}" + (phone == null ? "" : $" · tél. {phone}")
                    + " · un établissement de ce nom existe déjà dans cette ville";
                await _ntfy.PublishAdminAsync("Établissement à rattacher", message, priority: "high",
                    type: "InstitutionOnboarding", relatedEntityType: "User", relatedEntityId: me);
                return Ok(new { data = new { attached = false, reason = "exists" }, success = true });
            }

            var now = DateTime.UtcNow;
            var created = new Backend.Models.Entities.Institution
            {
                Name = name,
                City = city,
                Country = "CM",
                Phone = phone,
                Email = user.Email,
                Type = req.Type,
                Mode = mode,
                Cycles = string.Join(',', cycles),
                Subsystem = subsystem,
                Teaching = teaching,
                StudentsEstimate = estimate,
                Goals = string.Join(',', goals),
                OnboardedAt = now,
                CreatedByUserId = me,
                VerifiedAt = null,
                IsActive = true,
                CreatedAt = now,
            };
            _db.Institutions.Add(created);
            await _db.SaveChangesAsync();
            user.InstitutionId = created.Id;
            await _db.SaveChangesAsync();

            await _ntfy.PublishAdminAsync("Nouvel établissement à vérifier",
                $"{name} ({city}) · mode {mode} · {req.Type} · compte {user.Email}" + (phone == null ? "" : $" · tél. {phone}"),
                priority: "high", type: "InstitutionOnboarding", relatedEntityType: "Institution", relatedEntityId: created.Id);
            return Ok(new { data = new { attached = true, created = true, verified = false, mode }, success = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving institution onboarding");
            return StatusCode(500, new { success = false, error = "Internal server error" });
        }
    }
}
