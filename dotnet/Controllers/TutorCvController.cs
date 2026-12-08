using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Extensions;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Utils;

namespace Backend.Controllers;

public record TutorCvEntryDto(
    int? Id, string Kind, string Title, string? Organization, string? Location,
    int? StartYear, int? EndYear, bool IsCurrent, string? Description);

public record TutorCvDto(List<TutorCvEntryDto> Entries, string? CvFileUrl, DateTime? UpdatedAt);

public record SaveTutorCvRequest(List<TutorCvEntryDto>? Entries, string? CvFileUrl);

/// <summary>
/// CV des tuteurs (07/12/2026) : le tuteur saisit son parcours (diplômes et formations,
/// expériences, certifications) et peut joindre un CV en PDF ; sa fiche publique du catalogue
/// des tuteurs l'affiche, pour que les familles jugent de son sérieux et de ses compétences.
/// </summary>
[ApiController]
[Route("api/tutor-profile")]
[Authorize]
public class TutorCvController : ControllerBase
{
    public const int MaxEntries = 30;
    private const long MaxCvBytes = 10 * 1024 * 1024;

    private readonly ApplicationDbContext _db;
    private readonly IStorageService _storage;
    private readonly ILogger<TutorCvController> _logger;

    public TutorCvController(ApplicationDbContext db, IStorageService storage, ILogger<TutorCvController> logger)
    {
        _db = db;
        _storage = storage;
        _logger = logger;
    }

    /// <summary>Mon CV (vide tant que je n'ai pas de profil tuteur ; n'en crée jamais).</summary>
    [HttpGet("me/cv")]
    public async Task<ActionResult<TutorCvDto>> GetMine()
    {
        var me = User.GetUserId();
        var profile = await _db.TutorProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == me);
        if (profile == null) return Ok(new TutorCvDto(new List<TutorCvEntryDto>(), null, null));
        return Ok(await BuildAsync(profile));
    }

    /// <summary>Remplace mon CV (toutes les lignes, dans l'ordre donné).</summary>
    [HttpPut("me/cv")]
    public async Task<ActionResult<TutorCvDto>> SaveMine([FromBody] SaveTutorCvRequest req)
    {
        var me = User.GetUserId();
        var profile = await _db.TutorProfiles.Include(p => p.CvEntries).FirstOrDefaultAsync(p => p.UserId == me);
        if (profile == null)
            return Conflict(new { message = "Créez d'abord votre profil tuteur (Mode Tuteur), puis ajoutez votre CV." });

        var entries = req.Entries ?? new List<TutorCvEntryDto>();
        if (entries.Count > MaxEntries)
            return BadRequest(new { message = $"{MaxEntries} lignes au maximum dans le CV." });

        var error = Validate(entries);
        if (error != null) return BadRequest(new { message = error });

        var fileUrl = string.IsNullOrWhiteSpace(req.CvFileUrl) ? null : req.CvFileUrl.Trim();
        if (fileUrl != null && fileUrl != profile.CvFileUrl && !IsOurFile(fileUrl))
            return BadRequest(new { message = "Le CV en PDF doit être envoyé depuis la plateforme." });

        _db.TutorCvEntries.RemoveRange(profile.CvEntries);
        var order = 0;
        foreach (var e in entries)
        {
            _db.TutorCvEntries.Add(new TutorCvEntry
            {
                TutorProfileId = profile.Id,
                Kind = e.Kind,
                Title = e.Title.Trim(),
                Organization = Clean(e.Organization),
                Location = Clean(e.Location),
                StartYear = e.StartYear,
                EndYear = e.IsCurrent ? null : e.EndYear,
                IsCurrent = e.IsCurrent,
                Description = Clean(e.Description),
                SortOrder = order++,
            });
        }
        profile.CvFileUrl = fileUrl;
        profile.CvUpdatedAt = DateTime.UtcNow;
        profile.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return Ok(await BuildAsync(profile));
    }

    /// <summary>Envoi du CV complet en PDF (10 Mo au maximum) ; à enregistrer ensuite avec PUT me/cv.</summary>
    [HttpPost("me/cv/file")]
    [RequestSizeLimit(MaxCvBytes + 1024)]
    public async Task<IActionResult> UploadFile([FromForm] IFormFile file)
    {
        if (file == null || file.Length == 0) return BadRequest(new { message = "Fichier manquant." });
        if (file.Length > MaxCvBytes) return BadRequest(new { message = "Fichier trop volumineux (10 Mo maximum)." });
        if (!string.Equals(Path.GetExtension(file.FileName), ".pdf", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { message = "Le CV doit être un fichier PDF." });
        try
        {
            var key = $"tutor-cv/{User.GetUserId()}/{Guid.NewGuid():N}.pdf";
            await using var stream = file.OpenReadStream();
            var url = await _storage.PutAsync(stream, key, "application/pdf", HttpContext.RequestAborted);
            return Ok(new { url, fileName = file.FileName });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Tutor CV upload failed for user {UserId}", User.GetUserId());
            return StatusCode(500, new { message = "Envoi impossible pour l'instant." });
        }
    }

    /// <summary>CV public d'un tuteur visible dans le catalogue (même règle que sa fiche).</summary>
    [HttpGet("{userId:entityref}/cv")]
    [AllowAnonymous]
    public async Task<ActionResult<TutorCvDto>> GetPublic([FromRoute(Name = "userId")] string userIdRef)
    {
        if (await HttpContext.ResolveTutorUserRefAsync(userIdRef) is not { } userId) return NotFound();
        var profile = await _db.TutorProfiles.AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == userId && p.IsActive && p.User!.IsActive && !p.User.IsDeleted);
        if (profile == null) return NotFound(new { message = "Profil tuteur introuvable ou non actif." });
        return Ok(await BuildAsync(profile));
    }

    private async Task<TutorCvDto> BuildAsync(TutorProfile profile)
    {
        var rows = await _db.TutorCvEntries.AsNoTracking()
            .Where(e => e.TutorProfileId == profile.Id)
            .OrderBy(e => e.SortOrder).ThenBy(e => e.Id)
            .Select(e => new TutorCvEntryDto(e.Id, e.Kind, e.Title, e.Organization, e.Location,
                e.StartYear, e.EndYear, e.IsCurrent, e.Description))
            .ToListAsync();
        return new TutorCvDto(rows, AttachmentLinks.ForReader(profile.CvFileUrl, _storage, Request), profile.CvUpdatedAt);
    }

    public static string? Validate(IEnumerable<TutorCvEntryDto> entries)
    {
        var maxYear = DateTime.UtcNow.Year + 6;
        foreach (var e in entries)
        {
            if (e == null) return "Ligne de CV vide.";
            if (!TutorCvKinds.All.Contains(e.Kind)) return "Type de ligne inconnu (formation, expérience ou certification).";
            if (string.IsNullOrWhiteSpace(e.Title)) return "Chaque ligne du CV a besoin d'un intitulé (diplôme, poste ou certification).";
            if (e.Title.Trim().Length > 150) return "Intitulé trop long (150 caractères au maximum).";
            if ((e.Organization?.Length ?? 0) > 150) return "Nom de l'établissement ou de l'employeur trop long (150 caractères au maximum).";
            if ((e.Location?.Length ?? 0) > 100) return "Lieu trop long (100 caractères au maximum).";
            if ((e.Description?.Length ?? 0) > 600) return "Description trop longue (600 caractères au maximum).";
            if (e.StartYear is { } s && (s < 1950 || s > maxYear)) return "Année de début invalide.";
            if (!e.IsCurrent && e.EndYear is { } end && (end < 1950 || end > maxYear)) return "Année de fin invalide.";
            if (!e.IsCurrent && e.StartYear is { } a && e.EndYear is { } b && b < a) return "L'année de fin précède l'année de début.";
        }
        return null;
    }

    private bool IsOurFile(string url)
    {
        if (url.StartsWith("/uploads/", StringComparison.Ordinal)) return true;
        var bucket = $"https://{_storage.Bucket}.s3.{_storage.Region}.amazonaws.com/tutor-cv/";
        var pub = _storage.PublicUrl("tutor-cv/");
        return url.StartsWith(bucket, StringComparison.OrdinalIgnoreCase) || url.StartsWith(pub, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}
