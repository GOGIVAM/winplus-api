using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using System.Net.Http.Json;
using Backend.Models.DTOs;
using Backend.Services;
using Backend.Extensions;
using Backend.Utils;

namespace Backend.Controllers;

[ApiController]
[Route("api/forums")]
[Produces("application/json")]
[Authorize]
public class ForumController : ControllerBase
{
    private readonly IForumService _forumService;
    private readonly INtfyService _ntfyService;
    private readonly ILogger<ForumController> _logger;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IPlatformSettings? _platformSettings;

    /// <summary>
    /// Lot 9.7a (18.2) : « Publication sur le forum » réglable dans l'admin.
    /// Désactivée, le forum reste lisible mais refuse sujets et réponses (503).
    /// </summary>
    private IActionResult? PostingDisabled() =>
        _platformSettings != null && !_platformSettings.GetBool(PlatformSettingDefinitions.ForumPostingEnabled)
            ? StatusCode(503, new { error = "La publication sur le forum est momentanément désactivée.", code = "forum_posting_disabled" })
            : null;

    public ForumController(IForumService forumService, INtfyService ntfyService, ILogger<ForumController> logger, IHttpClientFactory httpClientFactory, IServiceScopeFactory scopeFactory, IPlatformSettings? platformSettings = null)
    {
        _platformSettings = platformSettings;
        _forumService = forumService;
        _ntfyService = ntfyService;
        _logger = logger;
        _httpClientFactory = httpClientFactory;
        _scopeFactory = scopeFactory;
    }

    private async Task TriggerModerationAsync(int postId, int threadId, string content, int authorId)
    {
        try
        {
            var c = _httpClientFactory.CreateClient("FastApiClient");

            // Relayer le token de l'utilisateur courant vers FastAPI
            var token = HttpContext.Request.Headers.Authorization.FirstOrDefault();
            if (!string.IsNullOrEmpty(token) && token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                c.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token["Bearer ".Length..]);

            var response = await c.PostAsJsonAsync("/api/admin/moderate-content", new
            {
                post_id = postId,
                thread_id = threadId,
                content_text = content,
                author_id = authorId,
                confidence_threshold = 0.8,
            });

            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<ModerationResult>();
                // FastAPI retourne action = "hold_for_review" pour spam/inappropriate à haute confiance
                if (result?.Action == "hold_for_review")
                {
                    using var scope = _scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<Backend.Data.ApplicationDbContext>();
                    var post = await db.ForumPosts.FindAsync(postId);
                    if (post != null)
                    {
                        post.IsHidden = true;
                        await db.SaveChangesAsync();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Background moderation trigger failed for post {PostId}", postId);
        }
    }

    // Correspond à la réponse FastAPI /api/admin/moderate-content
    private sealed record ModerationResult(
        string? Verdict,
        double Confidence,
        string? Reason,
        string? Action   // "publish" | "hold_for_review" | "publish_with_flag"
    );

    /// <summary>
    /// Liste les threads du forum avec filtrage optionnel par catégorie
    /// </summary>
    [HttpGet("threads")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ForumThreadListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetThreads(
        [FromQuery] string? category,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        try
        {
            var result = await _forumService.GetThreadsAsync(category, page, pageSize);
            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting forum threads");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère un thread par son identifiant
    /// </summary>
    [HttpGet("threads/{id:entityref}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ForumThreadResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetThread([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumThreads) is not { } id) return NotFound();
        try
        {
            var result = await _forumService.GetThreadByIdAsync(id);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Thread not found" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting thread {ThreadId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Crée un nouveau thread
    /// </summary>
    [HttpPost("threads")]
    [ProducesResponseType(typeof(ForumThreadResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateThread([FromBody] CreateThreadRequest request)
    {
        if (PostingDisabled() is { } disabled) return disabled;
        if (!ModelState.IsValid)
            return BadRequest(ModelState);
        if (ContentModeration.Check(request.Title, request.Content) is { } refus) return ContentModeration.ToResult(refus);

        try
        {
            var userId = User.GetUserId();
            var thread = await _forumService.CreateThreadAsync(userId, request);
            return StatusCode(201, thread);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating forum thread");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Récupère les posts d'un thread et incrémente le compteur de vues
    /// </summary>
    [HttpGet("threads/{id:entityref}/posts")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ForumPostListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPosts([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumThreads) is not { } id) return NotFound();
        try
        {
            var result = await _forumService.GetPostsAsync(id);
            return Ok(result);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Thread not found" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting posts for thread {ThreadId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Crée un post dans un thread et notifie l'auteur du thread via Ntfy
    /// </summary>
    [HttpPost("threads/{id:entityref}/posts")]
    [ProducesResponseType(typeof(ForumPostResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreatePost([FromRoute(Name = "id")] string idRef, [FromBody] CreatePostRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumThreads) is not { } id) return NotFound();
        if (PostingDisabled() is { } disabled) return disabled;
        if (!ModelState.IsValid)
            return BadRequest(ModelState);
        if (ContentModeration.Check(request.Content) is { } refus) return ContentModeration.ToResult(refus);

        try
        {
            var userId = User.GetUserId();
            var post = await _forumService.CreatePostAsync(id, userId, request);

            _ = TriggerModerationAsync((post as dynamic)?.Id ?? 0, id, request.Content ?? "", userId);

            // Temps réel (lot 3) : la réponse apparaît tout de suite chez ceux qui ont le sujet ouvert.
            var tempsReel = HttpContext?.RequestServices.GetService<Backend.Services.TempsReel.ITempsReel>();
            if (tempsReel != null) await tempsReel.ForumReponseAsync(id, (int)((post as dynamic)?.Id ?? 0));

            // Notifie l'auteur du thread ET tous les abonnés (US-FOR-COM-01) 
            // avant cette correction, seul l'auteur était notifié.
            var threadAuthorId = await _forumService.GetThreadAuthorIdAsync(id);
            var followerIds = await _forumService.GetThreadFollowerIdsAsync(id);
            var notifyIds = new HashSet<int>(followerIds);
            if (threadAuthorId.HasValue) notifyIds.Add(threadAuthorId.Value);
            notifyIds.Remove(userId);

            // Awaité en séquence (pas Task.WhenAll) : PublishAsync touche le même
            // DbContext scope requête à chaque appel, et EF Core n'autorise pas les
            // accès concurrents sur une même instance. En fire-and-forget, le
            // DbContext pouvait en plus être détruit avant la fin de l'appel,
            // faisant échouer PublishAsync silencieusement (perte de notification).
            // Lot 10.6 : chaque destinataire dans sa langue (User.Locale).
            var localeDb = HttpContext?.RequestServices.GetService<Backend.Data.ApplicationDbContext>();
            foreach (var recipientId in notifyIds)
            {
                await _ntfyService.PublishLocalizedAsync(localeDb,
                    topic: $"winplus-user-{recipientId}",
                    title: new("Nouvelle réponse sur un fil suivi", "New reply in a thread you follow"),
                    message: new("Une nouvelle réponse a été ajoutée à un fil que vous suivez.",
                                 "A new reply has been added to a thread you follow."),
                    priority: "default",
                    tags: new[] { "speech_balloon" },
                    userId: recipientId,
                    type: "forum");
            }

            return StatusCode(201, post);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Thread not found" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating post for thread {ThreadId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Vote sur un post (up/down)  HTTP 409 si déjà voté
    /// </summary>
    [HttpPost("posts/{id:entityref}/vote")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> VoteOnPost([FromRoute(Name = "id")] string idRef, [FromBody] VoteRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumPosts) is not { } id) return NotFound();
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        try
        {
            var userId = User.GetUserId();
            await _forumService.VoteOnPostAsync(id, userId, request.Type);
            return Ok(new { success = true });
        }
        catch (ForumConflictException ex)
        {
            return Conflict(new { error = ex.Message });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Post not found" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error voting on post {PostId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Marque un post comme réponse acceptée  réservé à l'auteur du thread
    /// </summary>
    [HttpPost("posts/{id:entityref}/accept")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AcceptPost([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumPosts) is not { } id) return NotFound();
        try
        {
            var userId = User.GetUserId();
            await _forumService.AcceptPostAsync(id, userId);
            return Ok(new { success = true });
        }
        catch (ForumForbiddenException ex)
        {
            return StatusCode(403, new { error = ex.Message });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Post not found" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error accepting post {PostId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Soft-delete un thread  réservé à l'auteur ou aux admins
    /// </summary>
    [HttpDelete("threads/{id:entityref}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteThread([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumThreads) is not { } id) return NotFound();
        try
        {
            var userId = User.GetUserId();
            var userRole = User.GetUserRole();
            await _forumService.DeleteThreadAsync(id, userId, userRole);
            return Ok(new { success = true });
        }
        catch (ForumForbiddenException ex)
        {
            return StatusCode(403, new { error = ex.Message });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Thread not found" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting forum thread {ThreadId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── Module 42 : routes manquantes (décision §5.5.Q  construire le backend) ──
    //
    // forumService.ts (frontend) déclarait déjà ces quatre opérations sans
    // qu'aucune route ne les serve. L'entité de liaison ForumThreadFollow et
    // le calcul des abonnés existaient déjà pour la notification de réponse ;
    // il manquait seulement ces points d'entrée.

    /// <summary>
    /// Fil d'actualité du forum, trié et filtrable. Remplace l'ancien repli
    /// client (tri local + /forums/threads) côté frontend dès que déployé.
    /// Accessible sans connexion ; un visiteur anonyme ne voit jamais isFollowed
    /// et le filtre "followed" est ignoré pour lui plutôt que de lui renvoyer
    /// une liste vide qu'il confondrait avec une erreur.
    /// </summary>
    [HttpGet("threads/feed")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ForumThreadListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFeed(
        [FromQuery] string? category,
        [FromQuery] string? q,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string sort = "recent",
        [FromQuery] bool followed = false)
    {
        try
        {
            int? userId = (User?.Identity?.IsAuthenticated == true) ? User.GetUserId() : null;
            var result = await _forumService.GetFeedAsync(userId, category, page, pageSize, sort, followed, q);
            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting forum feed");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Identifiants des fils suivis par l'utilisateur courant.</summary>
    [HttpGet("follows")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFollows()
    {
        try
        {
            var threadIds = await _forumService.GetFollowedThreadIdsAsync(User.GetUserId());
            return Ok(new { threadIds });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting followed threads");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Suit un fil. Idempotent : suivre un fil déjà suivi ne crée pas de doublon.</summary>
    [HttpPost("threads/{id:entityref}/follow")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FollowThread([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumThreads) is not { } id) return NotFound();
        try
        {
            await _forumService.FollowThreadAsync(User.GetUserId(), id);
            return Ok(new { success = true, isFollowed = true });
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Thread not found" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error following forum thread {ThreadId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>Arrête de suivre un fil. Idempotent : ne pas suivre déjà n'est pas une erreur.</summary>
    [HttpDelete("threads/{id:entityref}/follow")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> UnfollowThread([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.ForumThreads) is not { } id) return NotFound();
        try
        {
            await _forumService.UnfollowThreadAsync(User.GetUserId(), id);
            return Ok(new { success = true, isFollowed = false });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error unfollowing forum thread {ThreadId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }
}
