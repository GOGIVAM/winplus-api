using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Backend.Extensions;
using Backend.Utils;
using Backend.Models.DTOs;
using Backend.Services;

namespace Backend.Controllers;

/// <summary>Avis élève sur les séances de cours particulier (US-REP-08, Module 6).</summary>
[ApiController]
[Route("api/tutor-reviews")]
[Produces("application/json")]
public class TutorReviewController : ControllerBase
{
    private readonly ITutorReviewService _service;

    public TutorReviewController(ITutorReviewService service)
    {
        _service = service;
    }

    /// <summary>L'élève note une séance effectuée (une seule fois par réservation).</summary>
    [HttpPost]
    [Authorize]
    public async Task<ActionResult<TutorReviewDto>> Submit([FromBody] SubmitTutorReviewRequestDto request)
    {
        if (ContentModeration.Check(request.Comment) is { } refus) return ContentModeration.ToResult(refus);
        try { return Ok(await _service.SubmitAsync(User.GetUserId(), request)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Le répétiteur répond publiquement à un avis.</summary>
    [HttpPost("{id:entityref}/reply")]
    [Authorize]
    public async Task<ActionResult<TutorReviewDto>> Reply([FromRoute(Name = "id")] string idRef, [FromBody] ReplyToTutorReviewRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorReviews) is not { } id) return NotFound();
        if (ContentModeration.Check(request.Reply) is { } refus) return ContentModeration.ToResult(refus);
        try { return Ok(await _service.ReplyAsync(User.GetUserId(), id, request.Reply)); }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Signale un avis comme abusif  l'équipe WinPlus tranche.</summary>
    [HttpPost("{id:entityref}/report")]
    [Authorize]
    public async Task<IActionResult> Report([FromRoute(Name = "id")] string idRef, [FromBody] ReportTutorReviewRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.TutorReviews) is not { } id) return NotFound();
        try
        {
            await _service.ReportAsync(User.GetUserId(), id, request.Reason);
            return Ok(new { message = "Avis signalé. L'équipe WinPlus va l'examiner." });
        }
        catch (InvalidOperationException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Avis publics d'un répétiteur (fiche publique).</summary>
    [HttpGet("tutor/{tutorUserId:entityref}")]
    [AllowAnonymous]
    public async Task<ActionResult<List<TutorReviewDto>>> GetForTutor([FromRoute(Name = "tutorUserId")] string tutorUserIdRef, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Plan UUID : l'entier (compte du tuteur) ou l'identifiant public du profil tuteur est accepté.
        if (await HttpContext.ResolveTutorUserRefAsync(tutorUserIdRef) is not { } tutorUserId) return NotFound();
        return Ok(await _service.GetForTutorAsync(tutorUserId, page, pageSize));
    }
}
