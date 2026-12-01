using Backend.Utils;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Backend.Extensions;
using Backend.Models.DTOs;
using Backend.Services;

namespace Backend.Controllers;

/// <summary>Sessions d'enseignement en ligne (Module 5  live/enregistrement/correction).</summary>
[ApiController]
[Route("api/sessions")]
[Authorize]
public class SessionsController : ControllerBase
{
    private readonly ITeachingSessionService _service;
    private readonly IHttpClientFactory _httpClientFactory;

    public SessionsController(ITeachingSessionService service, IHttpClientFactory httpClientFactory)
    {
        _service = service;
        _httpClientFactory = httpClientFactory;
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateSessionRequestDto request)
    {
        try
        {
            var teacherId = User.GetUserId();
            var session = await _service.CreateAsync(teacherId, request);
            return Ok(new { data = session, success = true });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    /// <summary>Sessions du professeur connecté (calendrier hebdomadaire, US-SES-02).</summary>
    [HttpGet("mine")]
    public async Task<IActionResult> GetMine([FromQuery] DateTime? from, [FromQuery] DateTime? to)
    {
        var teacherId = User.GetUserId();
        var sessions = await _service.GetTeacherSessionsAsync(teacherId, from, to);
        return Ok(new { data = sessions, success = true });
    }

    [HttpGet("{id:entityref}")]
    public async Task<IActionResult> Get([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Sessions) is not { } id) return NotFound();
        var session = await _service.GetByIdAsync(id, User.GetUserId());
        return session == null ? NotFound(new { success = false, error = "Session introuvable." }) : Ok(new { data = session, success = true });
    }

    /// <summary>Annulation avec notification et remboursement automatiques (US-SES-03).</summary>
    [HttpPost("{id:entityref}/cancel")]
    public async Task<IActionResult> Cancel([FromRoute(Name = "id")] string idRef, [FromBody] CancelSessionRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Sessions) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var session = await _service.CancelAsync(teacherId, id, request);
            return Ok(new { data = session, success = true });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    [HttpPost("{id:entityref}/enroll")]
    public async Task<IActionResult> Enroll([FromRoute(Name = "id")] string idRef, [FromBody] EnrollSessionRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Sessions) is not { } id) return NotFound();
        try
        {
            var studentId = User.GetUserId();
            var session = await _service.EnrollAsync(studentId, id, request);
            return Ok(new { data = session, success = true });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    /// <summary>
    /// WinAI résume la transcription collée par le professeur (US-SES-04).
    /// Pas de capture audio/vidéo dans ce projet : la transcription arrive en
    /// texte (copié depuis l'outil de visio externe, ou saisie de mémoire),
    /// WinAI la structure plutôt que de "transcrire" un flux qu'elle n'a pas.
    /// </summary>
    [HttpPost("{id:entityref}/summarize")]
    public async Task<IActionResult> Summarize([FromRoute(Name = "id")] string idRef, [FromBody] GenerateSessionSummaryRequestDto request, CancellationToken ct)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Sessions) is not { } id) return NotFound();
        // Audit des accès du 30/11 : {id} n'était jamais lu, tout compte consommait l'aide WinAI avec un identifiant
        // quelconque. La séance doit exister et appartenir au professeur, avant tout débit.
        if (!await _service.IsCreatedByAsync(User.GetUserId(), id))
            return NotFound(new { success = false, error = "Session introuvable ou non autorisée." });
        var client = _httpClientFactory.CreateClient("FastApiClient");
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/teacher/session-summary")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { transcript_text = request.TranscriptText })
        };
        var auth = HttpContext.Request.Headers["Authorization"].ToString();
        if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
        // Lot 9.7b (18.17) : compte-rendu demandé par le professeur = aide
        // WinAI (ai.feature.teacher_assist), débitée sur son budget.
        return await Backend.Services.Entitlements.AiGateProxy.ProxyAsync(this, HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>(),
            User.GetUserId(), Backend.Services.Entitlements.EntitlementCatalog.AiTeacherAssist, "", client, req, ct);
    }

    /// <summary>Enregistre le résumé édité par le professeur avant envoi.</summary>
    [HttpPut("{id:entityref}/summary")]
    public async Task<IActionResult> UpdateSummary([FromRoute(Name = "id")] string idRef, [FromBody] UpdateSessionSummaryRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Sessions) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            await _service.SetSummaryAsync(teacherId, id, request.SummaryText);
            return Ok(new { success = true });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
    }
}
