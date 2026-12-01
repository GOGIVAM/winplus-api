using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Backend.Extensions;
using Backend.Models.DTOs;
using Backend.Services;

using Backend.Utils;

namespace Backend.Controllers;

/// <summary>
/// Lot 9.5 (suivi 17.11, 17.12, 17.16) : écrans admin de la vérification des
/// tuteurs pour le présentiel (pièces d'identité + selfie, entretiens assistés
/// par WinAI) et de la sécurité (signalements, suspensions, levée avec motif,
/// historique, contrôle des séances présentielles avec un tuteur non vérifié).
/// Les fichiers d'identité ne sont lisibles qu'ici, par URL présignée de
/// quelques minutes (ou, en stockage local de développement, par
/// l'endpoint « files/{kind} » protégé par le même contrôle admin).
/// </summary>
[ApiController]
[Route("api/admin/tutor-verification")]
[Authorize(Policy = "AdminOnly")]
[Produces("application/json")]
public class AdminTutorVerificationController : ControllerBase
{
    private readonly ITutorVerificationService _verification;
    private readonly ITutorReportService _reports;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AdminTutorVerificationController> _logger;
    private readonly IAdminAuditService _audit;

    public AdminTutorVerificationController(ITutorVerificationService verification, ITutorReportService reports,
        IHttpClientFactory httpClientFactory, ILogger<AdminTutorVerificationController> logger, IAdminAuditService audit)
    {
        _audit = audit;
        _verification = verification;
        _reports = reports;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static TutorIdentityUpload? Upload(IFormFile? file) =>
        file == null || file.Length == 0 ? null : new TutorIdentityUpload(file.OpenReadStream(), file.FileName, file.ContentType, file.Length);

    private async Task<ActionResult> Run<T>(Func<Task<T>> action)
    {
        try { return Ok(await action()); }
        catch (UnauthorizedAccessException ex) { return StatusCode(403, new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Lot 9.7a (18.3) : même exécution, puis une ligne au journal d'audit si l'action a réussi.</summary>
    private async Task<ActionResult> RunAudited<T>(Func<Task<T>> action, string auditAction, string targetType, int targetId,
        object? after = null, string? reason = null)
    {
        var result = await Run(action);
        if (result is OkObjectResult)
            await this.AuditAsync(_audit, auditAction, targetType, targetId, after: after, reason: reason);
        return result;
    }

    // ── Pièce d'identité + selfie ──

    [HttpGet("identity-checks")]
    public Task<ActionResult> IdentityChecks([FromQuery] string? status) => Run(() => _verification.GetIdentityChecksAsync(status));

    /// <summary>URL de lecture courtes (présignées) du recto, du verso et du selfie, pour la comparaison.</summary>
    [HttpGet("identity-checks/{id:entityref}/files")]
    public async Task<ActionResult> IdentityFiles([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorIdentityChecks) is not { } id) return NotFound();
        Response.Headers["Cache-Control"] = "no-store";
        return await Run(() => _verification.GetIdentityFilesAsync(id, "/api/admin/tutor-verification/identity-checks"));
    }

    /// <summary>Lecture d'un fichier en stockage privé local (développement, sans S3).</summary>
    [HttpGet("identity-checks/{id:entityref}/files/{kind}")]
    public async Task<IActionResult> IdentityFile([FromRoute(Name = "id")] string idRef, string kind)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorIdentityChecks) is not { } id) return NotFound();
        var file = await _verification.OpenIdentityFileAsync(id, kind);
        if (file is not { } f) return NotFound();
        Response.Headers["Cache-Control"] = "no-store";
        return File(f.Content, f.ContentType);
    }

    [HttpPost("identity-checks/{id:entityref}/approve")]
    public async Task<ActionResult> ApproveIdentity([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorIdentityChecks) is not { } id) return NotFound();
        return await RunAudited(() => _verification.ReviewIdentityAsync(User.GetUserId(), id, true, null),
        Backend.Models.Entities.AdminAuditActions.TutorIdentityDecided, "TutorIdentityCheck", id, new { decision = "approved" });
    }

    [HttpPost("identity-checks/{id:entityref}/reject")]
    public async Task<ActionResult> RejectIdentity([FromRoute(Name = "id")] string idRef, [FromBody] ReasonRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorIdentityChecks) is not { } id) return NotFound();
        return await RunAudited(() => _verification.ReviewIdentityAsync(User.GetUserId(), id, false, request?.Reason),
            Backend.Models.Entities.AdminAuditActions.TutorIdentityDecided, "TutorIdentityCheck", id, new { decision = "rejected" }, request?.Reason);
    }

    // ── Entretiens ──

    [HttpGet("interviews")]
    public Task<ActionResult> Interviews([FromQuery] string? status) => Run(() => _verification.GetInterviewsAsync(status));

    [HttpGet("interviews/{id:entityref}")]
    public async Task<ActionResult> Interview([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorVerificationInterviews) is not { } id) return NotFound();
        return await Run(() => _verification.GetInterviewAsync(id));
    }

    [HttpPost("interviews/{id:entityref}/schedule")]
    public async Task<ActionResult> Schedule([FromRoute(Name = "id")] string idRef, [FromBody] ScheduleInterviewDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorVerificationInterviews) is not { } id) return NotFound();
        return await Run(() => _verification.ScheduleInterviewAsync(User.GetUserId(), id, request));
    }

    [HttpPut("interviews/{id:entityref}/notes")]
    public async Task<ActionResult> SaveNotes([FromRoute(Name = "id")] string idRef, [FromBody] SaveInterviewNotesDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorVerificationInterviews) is not { } id) return NotFound();
        return await Run(() => _verification.SaveInterviewNotesAsync(User.GetUserId(), id, request));
    }

    [HttpPost("interviews/{id:entityref}/complete")]
    public async Task<ActionResult> Complete([FromRoute(Name = "id")] string idRef, [FromBody] CompleteInterviewDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorVerificationInterviews) is not { } id) return NotFound();
        return await RunAudited(() => _verification.CompleteInterviewAsync(User.GetUserId(), id, request),
            Backend.Models.Entities.AdminAuditActions.TutorInterviewCompleted, "TutorInterview", id, request);
    }

    /// <summary>L'agent joint au dossier la pièce d'identité et le selfie pris pendant l'entretien.</summary>
    [HttpPost("interviews/{id:entityref}/identity")]
    [RequestSizeLimit(3 * TutorVerificationService.MaxIdentityFileBytes + 64 * 1024)]
    public async Task<ActionResult> InterviewIdentity([FromRoute(Name = "id")] string idRef, [FromForm] string documentType,
        [FromForm] IFormFile? front, [FromForm] IFormFile? back, [FromForm] IFormFile? selfie)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorVerificationInterviews) is not { } id) return NotFound();
        if (Upload(front) is not { } f) return BadRequest(new { message = "Ajoute la photo du recto de la pièce d'identité." });
        if (Upload(selfie) is not { } s) return BadRequest(new { message = "Ajoute le selfie pris pendant l'entretien." });
        return await Run(() => _verification.SubmitIdentityForInterviewAsync(User.GetUserId(), id, documentType, f, Upload(back), s));
    }

    // ── WinAI assiste l'agent ──
    // Le contexte (matières, niveaux, spécialités) est lu en base ici, jamais
    // repris du client ; l'appel Python relaie le jeton de l'admin, contrôlé
    // côté FastAPI par require_user_or_service(roles=("admin",)).

    private async Task<JsonElement?> CallWinAiAsync(string path, object body, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("FastApiClient");
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        var auth = HttpContext.Request.Headers["Authorization"].ToString();
        if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
        try
        {
            using var res = await client.SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                _logger.LogWarning("WinAI {Path} : {Status} {Body}", path, (int)res.StatusCode, text.Length > 300 ? text[..300] : text);
                return null;
            }
            return JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "WinAI {Path} injoignable", path);
            return null;
        }
    }

    /// <summary>Guide d'entretien et grille d'évaluation générés par WinAI selon le profil du tuteur.</summary>
    [HttpPost("interviews/{id:entityref}/ai-guide")]
    public async Task<ActionResult> AiGuide([FromRoute(Name = "id")] string idRef, CancellationToken ct)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorVerificationInterviews) is not { } id) return NotFound();
        AdminInterviewDto interview;
        try { interview = await _verification.GetInterviewAsync(id); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }

        var result = await CallWinAiAsync("/api/admin/tutor-interview/guide", new
        {
            subjects = interview.Subjects,
            levels = interview.Levels,
            specialties = interview.Specialties,
            teaching_style = interview.TeachingStyle,
            bio = interview.Bio,
            format = interview.Format,
        }, ct);
        if (result == null)
            return StatusCode(502, new { message = "WinAI est momentanément indisponible. Réessaie dans un instant." });
        return await Run(() => _verification.SaveInterviewAiAsync(id, result.Value.GetRawText(), null));
    }

    /// <summary>Brouillon de compte rendu rédigé par WinAI à partir des notes et de la grille de l'agent.</summary>
    [HttpPost("interviews/{id:entityref}/ai-report")]
    public async Task<ActionResult> AiReport([FromRoute(Name = "id")] string idRef, CancellationToken ct)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorVerificationInterviews) is not { } id) return NotFound();
        AdminInterviewDto interview;
        try { interview = await _verification.GetInterviewAsync(id); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
        if (string.IsNullOrWhiteSpace(interview.AgentNotes) || interview.AgentNotes.Trim().Length < 20)
            return BadRequest(new { message = "Enregistre d'abord tes notes d'entretien (20 caractères au moins)." });

        object? scores = null;
        object? grid = null;
        try { if (!string.IsNullOrWhiteSpace(interview.ScoresJson)) scores = JsonDocument.Parse(interview.ScoresJson).RootElement.Clone(); } catch (JsonException) { }
        try
        {
            if (!string.IsNullOrWhiteSpace(interview.GuideJson)
                && JsonDocument.Parse(interview.GuideJson).RootElement.TryGetProperty("grid", out var g))
                grid = g.Clone();
        }
        catch (JsonException) { }

        var result = await CallWinAiAsync("/api/admin/tutor-interview/report", new
        {
            subjects = interview.Subjects,
            levels = interview.Levels,
            format = interview.Format,
            notes = interview.AgentNotes,
            scores,
            grid,
            identity_attached = interview.Identity != null,
            identity_approved = interview.HasApprovedIdentity,
        }, ct);
        if (result == null)
            return StatusCode(502, new { message = "WinAI est momentanément indisponible. Réessaie dans un instant." });
        var draft = result.Value.TryGetProperty("report", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : result.Value.GetRawText();
        return await Run(() => _verification.SaveInterviewAiAsync(id, null, draft));
    }

    // ── Caution (révocation par un admin si besoin) ──

    [HttpPost("endorsements/{id:entityref}/revoke")]
    public async Task<ActionResult> RevokeEndorsement([FromRoute(Name = "id")] string idRef, [FromBody] ReasonRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorInstitutionEndorsements) is not { } id) return NotFound();
        return await RunAudited(() => _verification.RevokeEndorsementAsync(User.GetUserId(), id, request?.Reason, asAdmin: true),
            Backend.Models.Entities.AdminAuditActions.TutorEndorsementRevoked, "TutorEndorsement", id, reason: request?.Reason);
    }

    // ── Signalements, suspensions, historique, contrôle ──

    [HttpGet("reports")]
    public Task<ActionResult> Reports([FromQuery] string? status, [FromQuery] int? tutorProfileId) =>
        Run(() => _reports.GetReportsAsync(status, tutorProfileId));

    [HttpPost("reports/{id:entityref}/review")]
    public async Task<ActionResult> ReviewReport([FromRoute(Name = "id")] string idRef, [FromBody] ReasonRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorReports) is not { } id) return NotFound();
        return await RunAudited(() => _reports.MarkReviewedAsync(User.GetUserId(), id, request?.Reason),
            Backend.Models.Entities.AdminAuditActions.TutorReportReviewed, "TutorReport", id, reason: request?.Reason);
    }

    [HttpGet("suspensions")]
    public Task<ActionResult> Suspensions() => Run(() => _reports.GetSuspendedAsync());

    [HttpGet("tutors/{tutorProfileId:entityref}")]
    public async Task<ActionResult> SafetyFile([FromRoute(Name = "tutorProfileId")] string tutorProfileIdRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(tutorProfileIdRef, db => db.TutorProfiles) is not { } tutorProfileId) return NotFound();
        return await Run(() => _reports.GetSafetyFileAsync(tutorProfileId));
    }

    [HttpPost("tutors/{tutorProfileId:entityref}/lift-suspension")]
    public async Task<ActionResult> LiftSuspension([FromRoute(Name = "tutorProfileId")] string tutorProfileIdRef, [FromBody] ReasonRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(tutorProfileIdRef, db => db.TutorProfiles) is not { } tutorProfileId) return NotFound();
        return await RunAudited(() => _reports.LiftSuspensionAsync(User.GetUserId(), tutorProfileId, request?.Reason),
            Backend.Models.Entities.AdminAuditActions.TutorSuspensionLifted, "TutorProfile", tutorProfileId, reason: request?.Reason);
    }

    /// <summary>Contrôle : séances présentielles à venir avec un tuteur non vérifié ou suspendu (non annulées).</summary>
    [HttpGet("in-person-control")]
    public Task<ActionResult> InPersonControl() => Run(() => _verification.GetInPersonControlAsync());
}
