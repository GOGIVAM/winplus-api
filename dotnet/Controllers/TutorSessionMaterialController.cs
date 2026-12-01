using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Backend.Extensions;
using Backend.Models.DTOs;
using Backend.Services;

using Backend.Utils;

namespace Backend.Controllers;

/// <summary>
/// Lot 9.6 (suivi 17.5) : support de séance généré par WinAI (cours, quiz,
/// exercices) pour une séance de tutorat. Le tuteur génère (débit de SES
/// tokens, droit ai.feature.session_material), relance, modifie et partage ;
/// les élèves participants consultent et répondent ; le payeur consulte.
/// Tout est affiché dans l'application : aucune route de téléchargement.
/// </summary>
[ApiController]
[Route("api/tutor-bookings")]
[Authorize]
[Produces("application/json")]
public class TutorSessionMaterialController : ControllerBase
{
    private readonly ITutorSessionMaterialService _service;

    public TutorSessionMaterialController(ITutorSessionMaterialService service) => _service = service;

    private async Task<IActionResult> Run(Func<Task<object>> action)
    {
        try { return Ok(await action()); }
        catch (TutorSessionMaterialForbiddenException ex) { return StatusCode(403, new { message = ex.Message }); }
        catch (TutorSessionMaterialGenerationException ex) { return StatusCode(502, new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Support de la séance vu par le compte connecté (tuteur, participant ou payeur).</summary>
    [HttpGet("{id:entityref}/material")]
    public async Task<IActionResult> Get([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorBookings) is not { } id) return NotFound();
        return await Run(async () => await _service.GetAsync(User.GetUserId(), id));
    }

    /// <summary>Le tuteur génère ou relance la génération (copie de travail, non partagée).</summary>
    [HttpPost("{id:entityref}/material/generate")]
    public async Task<IActionResult> Generate([FromRoute(Name = "id")] string idRef, [FromBody] GenerateTutorSessionMaterialRequestDto? request, CancellationToken ct)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorBookings) is not { } id) return NotFound();
        try
        {
            var (refusal, view) = await _service.GenerateAsync(User.GetUserId(), id, request?.Instructions,
                HttpContext.Request.Headers["Authorization"].ToString(), automatic: false, ct);
            return refusal ?? Ok(view);
        }
        catch (TutorSessionMaterialForbiddenException ex) { return StatusCode(403, new { message = ex.Message }); }
        catch (TutorSessionMaterialGenerationException ex) { return StatusCode(502, new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Le tuteur enregistre ses modifications de la copie de travail.</summary>
    [HttpPut("{id:entityref}/material")]
    public async Task<IActionResult> Update([FromRoute(Name = "id")] string idRef, [FromBody] UpdateTutorSessionMaterialRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorBookings) is not { } id) return NotFound();
        return await Run(async () => await _service.UpdateAsync(User.GetUserId(), id, request.Content));
    }

    /// <summary>Le tuteur partage la copie de travail avec les participants et le payeur.</summary>
    [HttpPost("{id:entityref}/material/share")]
    public async Task<IActionResult> Share([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorBookings) is not { } id) return NotFound();
        return await Run(async () => await _service.ShareAsync(User.GetUserId(), id));
    }

    /// <summary>Un élève participant envoie ses réponses (quiz noté, exercices transmis au tuteur).</summary>
    [HttpPost("{id:entityref}/material/submit")]
    public async Task<IActionResult> Submit([FromRoute(Name = "id")] string idRef, [FromBody] SubmitTutorSessionMaterialRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorBookings) is not { } id) return NotFound();
        return await Run(async () => await _service.SubmitAsync(User.GetUserId(), id, request));
    }

    /// <summary>Réglage du tuteur : génération automatique à l'acceptation d'une séance (désactivée par défaut).</summary>
    [HttpGet("session-material/settings")]
    public Task<IActionResult> GetSettings() => Run(async () => await _service.GetSettingsAsync(User.GetUserId()));

    [HttpPut("session-material/settings")]
    public Task<IActionResult> SetSettings([FromBody] TutorSessionMaterialSettingsDto request) =>
        Run(async () => await _service.SetSettingsAsync(User.GetUserId(), request.AutoGenerateOnAccept));
}
