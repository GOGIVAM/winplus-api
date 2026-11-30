using Amazon.S3;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Services;
using Microsoft.AspNetCore.Mvc;
using Backend.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Backend.Controllers;

/// <summary>
/// API pour gérer les Révisions/Guides d'Étude
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
public class RevisionsController : ControllerBase
{
    /// <summary>
    /// Audit des accès du 30/11 : les brouillons (fiches créées par l'administration, non publiées) étaient lisibles
    /// sans connexion (liste, recherche, filtre, matière, fiche). Seule l'administration les voit.
    /// </summary>
    private bool IsAdminViewer() => User?.Identity?.IsAuthenticated == true && User.IsInRole("admin");

    private readonly IRevisionService _revisionService;
    private readonly ApplicationDbContext _context;
    private readonly IStorageService _storage;
    private readonly INtfyService _ntfy;
    private readonly ILogger<RevisionsController> _logger;

    private readonly IAdminAuditService? _audit;

    /// <summary>Lot 9.7a (18.3) : publication, dépublication et suppression par l'admin journalisées.</summary>
    private Task AuditAsync(string action, int id, object after) =>
        _audit == null ? Task.CompletedTask : this.AuditAsync(_audit, action, "Revision", id, after: after);

    public RevisionsController(IRevisionService revisionService, ApplicationDbContext context, IStorageService storage, INtfyService ntfy, ILogger<RevisionsController> logger,
        IAdminAuditService? audit = null)
    {
        _audit = audit;
        _revisionService = revisionService;
        _context = context;
        _storage = storage;
        _ntfy = ntfy;
        _logger = logger;
    }

    /// <summary>
    /// Récupère toutes les révisions avec pagination
    /// </summary>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<RevisionDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionDto>>> GetAllRevisions([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var revisions = await _revisionService.GetAllRevisionsAsync(page, pageSize, IsAdminViewer());
        return Ok(revisions);
    }

    /// <summary>
    /// Récupère une révision par son ID
    /// </summary>
    [HttpGet("{id}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(RevisionDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<RevisionDto>> GetRevisionById(int id)
    {
        int? viewer = null;
        if (User.Identity?.IsAuthenticated == true) { try { viewer = User.GetUserId(); } catch { viewer = null; } }
        var revision = await _revisionService.GetRevisionByIdAsync(id, viewer, IsAdminViewer());
        if (revision == null)
            return NotFound(new { message = "Revision not found" });

        return Ok(revision);
    }

    /// <summary>
    /// Récupère les révisions filtrées
    /// </summary>
    [HttpPost("filter")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<RevisionDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionDto>>> SearchRevisions([FromBody] RevisionSearchFilterDto filter)
    {
        var revisions = await _revisionService.GetRevisionsAsync(filter, IsAdminViewer());
        return Ok(revisions);
    }

    /// <summary>
    /// Récupère les révisions par sujet
    /// </summary>
    [HttpGet("by-subject/{subject}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<RevisionDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionDto>>> GetRevisionsBySubject(string subject, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var revisions = await _revisionService.GetRevisionsBySubjectAsync(subject, page, pageSize, IsAdminViewer());
        return Ok(revisions);
    }

    /// <summary>
    /// Récupère les révisions assignées à l'utilisateur courant
    /// </summary>
    [HttpGet("me/assigned")]
    [ProducesResponseType(typeof(IEnumerable<RevisionDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionDto>>> GetMyAssignedRevisions([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var revisions = await _revisionService.GetAssignedRevisionsAsync(userId, page, pageSize);
        return Ok(revisions);
    }

    /// <summary>
    /// Recherche des révisions
    /// </summary>
    [HttpGet("search")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<RevisionDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionDto>>> SearchRevisions([FromQuery] string q, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var revisions = await _revisionService.SearchRevisionsAsync(q, page, pageSize, IsAdminViewer());
        return Ok(revisions);
    }

    /// <summary>
    /// Récupère les révisions publiées
    /// </summary>
    [HttpGet("published")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(IEnumerable<RevisionDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionDto>>> GetPublishedRevisions([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var revisions = await _revisionService.GetPublishedRevisionsAsync(page, pageSize);
        return Ok(revisions);
    }

    /// <summary>
    /// Démarre une révision pour l'utilisateur courant
    /// </summary>
    [HttpPost("{revisionId}/start")]
    [ProducesResponseType(typeof(RevisionEnrollmentDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<RevisionEnrollmentDto>> StartRevision(int revisionId, [FromBody] StartRevisionRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            var userId = GetUserId();
            if (userId == 0)
                return Unauthorized(new { message = "User not authenticated" });

            var enrollment = await _revisionService.StartRevisionAsync(revisionId, userId, request);
            return Ok(enrollment);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Revision not found" });
        }
    }

    /// <summary>
    /// Complète une révision pour l'utilisateur courant
    /// </summary>
    [HttpPost("{revisionId}/complete")]
    [ProducesResponseType(typeof(RevisionEnrollmentDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<RevisionEnrollmentDto>> CompleteRevision(int revisionId, [FromBody] CompleteRevisionRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            var userId = GetUserId();
            if (userId == 0)
                return Unauthorized(new { message = "User not authenticated" });

            var enrollment = await _revisionService.CompleteRevisionAsync(revisionId, userId, request);
            return Ok(enrollment);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Revision not found" });
        }
    }

    /// <summary>
    /// Récupère la progression de l'utilisateur courant dans une révision
    /// </summary>
    [HttpGet("{revisionId}/progress")]
    [ProducesResponseType(typeof(RevisionProgressResponseDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<RevisionProgressResponseDto>> GetRevisionProgress(int revisionId)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var progress = await _revisionService.GetRevisionProgressAsync(revisionId, userId);
        if (progress == null)
            return NotFound(new { message = "Revision or enrollment not found" });

        return Ok(progress);
    }

    /// <summary>
    /// Crée une nouvelle révision (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPost]
    [ProducesResponseType(typeof(RevisionDto), 201)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<RevisionDto>> CreateRevision([FromBody] CreateRevisionRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var revision = await _revisionService.CreateRevisionAsync(request);
        return CreatedAtAction(nameof(GetRevisionById), new { id = revision.Id }, revision);
    }

    /// <summary>
    /// Met à jour une révision (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(RevisionDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<RevisionDto>> UpdateRevision(int id, [FromBody] UpdateRevisionRequestDto request)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            var revision = await _revisionService.UpdateRevisionAsync(id, request);
            return Ok(revision);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Revision not found" });
        }
    }

    /// <summary>
    /// Publie une révision (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPost("{id}/publish")]
    [ProducesResponseType(typeof(RevisionDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<RevisionDto>> PublishRevision(int id)
    {
        try
        {
            var revision = await _revisionService.PublishRevisionAsync(id);
            await AuditAsync(Backend.Models.Entities.AdminAuditActions.LearningPublished, id, new { isPublished = true });
            return Ok(revision);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Revision not found" });
        }
    }

    /// <summary>
    /// Dépublie une révision (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpPost("{id}/unpublish")]
    [ProducesResponseType(typeof(RevisionDto), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<RevisionDto>> UnpublishRevision(int id)
    {
        try
        {
            var revision = await _revisionService.UnpublishRevisionAsync(id);
            await AuditAsync(Backend.Models.Entities.AdminAuditActions.LearningPublished, id, new { isPublished = false });
            return Ok(revision);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Revision not found" });
        }
    }

    /// <summary>
    /// Supprime une révision (Admin only)
    /// </summary>
    [Authorize(Roles = "admin")]
    [HttpDelete("{id}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> DeleteRevision(int id)
    {
        var result = await _revisionService.DeleteRevisionAsync(id);
        if (!result)
            return NotFound(new { message = "Revision not found" });
        await AuditAsync(Backend.Models.Entities.AdminAuditActions.CatalogItemDeleted, id, new { deleted = true });

        return NoContent();
    }

    /// <summary>
    /// Récupère les statistiques d'une révision
    /// </summary>
    [HttpGet("{id}/stats")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(object), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<object>> GetRevisionStats(int id)
    {
        try
        {
            var stats = await _revisionService.GetRevisionStatsAsync(id);
            return Ok(stats);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { message = "Revision not found" });
        }
    }

    /// <summary>
    /// Assigne automatiquement des révisions basées sur les scores de l'utilisateur courant
    /// </summary>
    [HttpPost("me/auto-assign")]
    [ProducesResponseType(typeof(IEnumerable<RevisionEnrollmentDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionEnrollmentDto>>> AutoAssignRevisions()
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var enrollments = await _revisionService.AssignRevisionsBasedOnScoresAsync(userId);
        return Ok(enrollments);
    }

    /// <summary>
    /// Génère une fiche de révision personnalisée par IA pour l'utilisateur
    /// courant (erreurs de quiz récentes, épreuves téléchargées, objectifs
    /// actifs) et l'y inscrit aussitôt.
    /// </summary>
    [HttpPost("me/generate")]
    [ProducesResponseType(typeof(RevisionDto), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<RevisionDto>> GenerateRevision([FromBody] GenerateRevisionRequestDto? request)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        // Lot 9.7b (18.17) : fiche générée par WinAI à la demande, incluse
        // dans tous les plans et débitée sur le budget au coût réel.
        // Atelier WinAI : sources choisies, contrôlées et traduites AVANT la réserve de quota.
        Backend.Services.WinAi.ResolvedSources? resolved = null;
        GenerationSources? sources = null;
        if (request?.Sources is { Count: > 0 })
        {
            try
            {
                var sourceService = HttpContext.RequestServices.GetRequiredService<Backend.Services.WinAi.IWinAiSourceService>();
                resolved = await sourceService.ResolveAsync(userId, Backend.Extensions.ClaimsPrincipalExtensions.IsAdmin(User),
                    request.Sources.Select(x => new Backend.Services.WinAi.SourceRef(x.Type, x.Id)).ToList(), HttpContext.RequestAborted);
                sources = new GenerationSources { Filter = resolved.Filter, Context = resolved.ContextText };
            }
            catch (Backend.Services.WinAi.WinAiSourceException e)
            {
                return StatusCode(e.Status, new { success = false, error = e.Message, code = e.Code, message = e.Message });
            }
        }

        var gate = HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>();
        var ticket = await gate.BeginIncludedAsync(userId, "revision_sheet", HttpContext.RequestAborted);
        if (!ticket.Allowed) return (ActionResult)ticket.Refusal!;
        var served = false;
        try
        {
            var revision = await _revisionService.GenerateAIRevisionAsync(userId, request?.Subject, request?.Topic, request?.Difficulty, sources);
            served = true;
            if (resolved != null && sources?.Citations is { } cits)
                revision.Sources = resolved.MapCitations(cits);
            return Ok(revision);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(503, new { message = ex.Message });
        }
        finally
        {
            await gate.CompleteAsync(ticket, served);
        }
    }

    /// <summary>
    /// Génère une fiche de révision pour un enfant lié, à partir des lacunes de
    /// l'ENFANT (ses quiz, objectifs, notes)  jamais celles du parent appelant.
    /// Réutilise GenerateAIRevisionAsync tel quel : la méthode est déjà
    /// paramétrée par userId, il suffit de lui passer childId au lieu de
    /// l'id de l'appelant (voir parent_decisions_session.md, fonctionnalité A).
    /// La fiche appartient à l'enfant (CreatedByUserId = childId), directement,
    /// sans brouillon intermédiaire côté parent  même modèle que l'achat de
    /// contenu pour un enfant.
    /// </summary>
    [HttpPost("for-child/generate")]
    [Authorize(Roles = "parent")]
    [ProducesResponseType(typeof(RevisionDto), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(403)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<RevisionDto>> GenerateRevisionForChild([FromBody] GenerateRevisionForChildRequestDto request)
    {
        var parentId = GetUserId();
        if (parentId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        if (string.IsNullOrWhiteSpace(request.Subject))
            return BadRequest(new { message = "La matière est requise." });

        var linked = await _context.ParentStudentLinks.AnyAsync(l =>
            l.ParentId == parentId && l.StudentId == request.ChildId && l.Status == "accepted");
        if (!linked)
            return StatusCode(403, new { message = "Cet enfant n'est pas lié à votre compte." });

        // Lot 9.7b (18.17) : demandée par le parent, débitée sur SON budget
        // WinAI (fonction incluse dans tous les plans).
        var gate = HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>();
        var ticket = await gate.BeginIncludedAsync(parentId, "revision_sheet", HttpContext.RequestAborted);
        if (!ticket.Allowed) return (ActionResult)ticket.Refusal!;
        var served = false;
        try
        {
            var revision = await _revisionService.GenerateAIRevisionAsync(request.ChildId, request.Subject, request.Topic, request.Difficulty);
            served = true;

            // Lot 10.6 : dans la langue de l'élève (User.Locale).
            var message = request.NotifyWithParentName
                ? new LocalizedText($"Ton parent t'a préparé une fiche de révision sur {revision.Subject}.",
                    $"Your parent has prepared a revision sheet on {revision.Subject} for you.")
                : new LocalizedText($"Une fiche de révision est disponible sur {revision.Subject}.",
                    $"A revision sheet on {revision.Subject} is available.");

            await _ntfy.PublishLocalizedAsync(_context,
                topic: $"winplus-user-{request.ChildId}",
                title: new("Nouvelle fiche de révision", "New revision sheet"),
                message: message,
                tags: new[] { "bookmark_tabs" },
                userId: request.ChildId,
                type: "revision",
                relatedEntityType: "revision",
                relatedEntityId: revision.Id);

            return Ok(revision);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(503, new { message = ex.Message });
        }
        finally
        {
            await gate.CompleteAsync(ticket, served);
        }
    }

    /// <summary>
    /// Fiches IA générées pour l'utilisateur courant, actives par défaut (ou
    /// masquées si includeHidden=true)  alimente l'onglet Actives/Masquées de
    /// RevisionHistoryTable.
    /// </summary>
    [HttpGet("me/generated")]
    [ProducesResponseType(typeof(IEnumerable<RevisionDto>), 200)]
    public async Task<ActionResult<IEnumerable<RevisionDto>>> GetMyGeneratedRevisions([FromQuery] bool includeHidden = false, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        // Lot 9.7a (18.1) : route publique, taille de page plafonnée.
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var revisions = await _revisionService.GetMyGeneratedRevisionsAsync(userId, includeHidden, page, pageSize);
        return Ok(revisions);
    }

    /// <summary>Masque une fiche IA de la liste active, sans toucher à sa progression.</summary>
    [HttpPost("{id}/hide")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> HideRevision(int id) => await SetRevisionHidden(id, true);

    /// <summary>Restaure une fiche IA masquée dans la liste active.</summary>
    [HttpPost("{id}/unhide")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> UnhideRevision(int id) => await SetRevisionHidden(id, false);

    private async Task<IActionResult> SetRevisionHidden(int id, bool hide)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        try
        {
            await _revisionService.HideRevisionAsync(userId, id, hide);
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
    }

    /// <summary>Signalement libre de l'élève sur une fiche IA.</summary>
    [HttpPost("{id}/feedback")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> SetRevisionFeedback(int id, [FromBody] RevisionFeedbackRequestDto request)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        try
        {
            await _revisionService.SetRevisionContentFeedbackAsync(userId, id, request.Feedback ?? "");
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
    }

    /// <summary>Supprime définitivement une fiche IA générée pour l'utilisateur courant.</summary>
    [HttpDelete("{id}/me")]
    [ProducesResponseType(204)]
    [ProducesResponseType(403)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> DeleteMyRevision(int id)
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        try
        {
            await _revisionService.DeleteMyRevisionAsync(userId, id);
            return NoContent();
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { message = ex.Message });
        }
    }

    /// <summary>Supprime définitivement les fiches déjà masquées de l'utilisateur courant.</summary>
    [HttpDelete("me/history")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> ClearMyRevisionHistory()
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        await _revisionService.ClearMyRevisionHistoryAsync(userId);
        return NoContent();
    }

    /// <summary>
    /// Dates de complétion de fiches (ascendantes)  alimente le graphique
    /// "Fiches terminées dans le temps" (Dashboard.jsx RevisionSection).
    /// </summary>
    [HttpGet("me/completions-timeline")]
    [ProducesResponseType(typeof(IEnumerable<DateTime>), 200)]
    public async Task<ActionResult<IEnumerable<DateTime>>> GetCompletionsTimeline()
    {
        var userId = GetUserId();
        if (userId == 0)
            return Unauthorized(new { message = "User not authenticated" });

        var timeline = await _revisionService.GetCompletionTimelineAsync(userId);
        return Ok(timeline);
    }

    /// <summary>
    /// Diffuse le document (PDF) d'une fiche de révision en ligne, comme
    /// SubjectsController.ViewStream pour une épreuve  jamais de lien S3 direct
    /// (privé depuis le retrait des ACL publiques), toujours via ce proxy
    /// authentifié.
    /// </summary>
    [HttpGet("{id}/document")]
    public async Task<IActionResult> ViewDocument(int id)
    {
        var revision = await _context.Revisions.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted);

        if (revision == null || string.IsNullOrWhiteSpace(revision.DocumentUrl))
            return NotFound(new { error = "Aucun document pour cette fiche." });

        if (!revision.IsPublished)
            return Forbid();

        try
        {
            var bucket = _storage.Bucket;
            var s3Key = ExtractS3Key(revision.DocumentUrl, bucket);

            using var s3 = _storage.CreateS3Client();
            using var obj = await s3.GetObjectAsync(bucket, s3Key);

            var buffer = new MemoryStream();
            await obj.ResponseStream.CopyToAsync(buffer);
            buffer.Position = 0;

            return File(buffer, "application/pdf");
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "NoSuchKey" or "NotFound" || ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // Le fichier référencé par DocumentUrl n'existe plus (ou pas encore)
            // dans le stockage  ce n'est pas une panne serveur mais un contenu
            // manquant, à re-téléverser depuis l'admin. Un 500 générique cachait
            // cette distinction et laissait l'utilisateur sur une erreur opaque.
            _logger.LogWarning(ex, "Document introuvable dans le stockage pour la fiche {RevisionId}", id);
            return NotFound(new { error = "Le document de cette fiche n'est plus disponible. Contactez un administrateur." });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Erreur lors du streaming du document de la fiche {RevisionId}", id);
            return StatusCode(500, new { error = "Impossible de charger le document pour le moment." });
        }
    }

    private static string ExtractS3Key(string documentUrl, string bucket)
    {
        if (documentUrl.StartsWith("s3://") || documentUrl.StartsWith("http"))
            return new Uri(documentUrl).AbsolutePath.TrimStart('/');
        return documentUrl;
    }

    private int GetUserId()
    {
        // ⚠ Correctif : l'ancienne version lisait FindFirst("sub"), or ASP.NET Core
        // remappe "sub" vers ClaimTypes.NameIdentifier à la validation du JWT.
        // Le claim était donc toujours introuvable → 0 → 401, y compris avec un
        // token parfaitement valide (d'où les boucles de refresh inutiles côté
        // frontend). L'extension partagée essaie user_id, NameIdentifier puis sub.
        try
        {
            return User.GetUserId();
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
