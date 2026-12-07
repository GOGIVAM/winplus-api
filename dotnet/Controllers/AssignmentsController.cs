using Backend.Utils;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Backend.Extensions;
using Backend.Models.DTOs;
using Backend.Services;

namespace Backend.Controllers;

/// <summary>
/// Devoirs, copies et corrections (Module 4  professeur_complete.md).
/// </summary>
[ApiController]
[Route("api/teacher/assignments")]
[Authorize(Roles = "teacher,admin")] // audit des accès du 30/11 : l'élève remet sa copie par /api/student/assignments/{id}/submit
public class AssignmentsController : ControllerBase
{
    private readonly IAssignmentService _service;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AssignmentsController> _logger;
    private readonly IStorageService? _storage;

    public AssignmentsController(IAssignmentService service, IHttpClientFactory httpClientFactory, ILogger<AssignmentsController> logger, IStorageService? storage = null)
    {
        _service = service;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _storage = storage;
    }

    /// <summary>
    /// Crée un devoir. Si un énoncé est fourni, génère aussitôt le barème
    /// WinAI (US-COR-05) en réutilisant /teacher/generate-correction  même
    /// génération que celle du flow de publication, appliquée ici à un
    /// devoir de classe plutôt qu'à une épreuve du catalogue.
    /// </summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateAssignmentRequestDto request)
    {
        try
        {
            var teacherId = User.GetUserId();
            var assignment = await _service.CreateAssignmentAsync(teacherId, request);

            if (request.GenerateRubric && !string.IsNullOrWhiteSpace(request.StatementText))
            {
                try
                {
                    var client = _httpClientFactory.CreateClient("FastApiClient");
                    using var req = new HttpRequestMessage(HttpMethod.Post, "/api/teacher/generate-correction")
                    {
                        Content = JsonContent.Create(new { exam_text = request.StatementText, subject = (string?)null, level = (string?)null })
                    };
                    var auth = HttpContext.Request.Headers["Authorization"].ToString();
                    if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
                    // Lot 9.7b (18.17) : barème WinAI = correction assistée
                    // (ai.feature.correction_assist), débitée sur le budget du
                    // professeur. Droit ou budget absent : devoir créé sans barème.
                    var gate = HttpContext.RequestServices.GetRequiredService<Backend.Services.Entitlements.IAiFeatureGate>();
                    var (ticket, sent) = await Backend.Services.Entitlements.AiGateProxy.SendAsync(gate, teacherId,
                        Backend.Services.Entitlements.EntitlementCatalog.AiCorrectionAssist, "", client, req, HttpContext.RequestAborted);
                    if (!ticket.Allowed)
                    {
                        return Ok(new { data = assignment, success = true, rubricSkipped = true,
                            rubricMessage = "Devoir créé sans barème WinAI : la correction assistée n'est pas incluse dans votre plan ou votre usage WinAI est épuisé." });
                    }
                    using var res = sent!;
                    if (res.IsSuccessStatusCode)
                    {
                        var rubricJson = await res.Content.ReadAsStringAsync();
                        await _service.SetRubricAsync(assignment.Id, rubricJson);
                        assignment.RubricJson = rubricJson;
                    }
                }
                catch (Exception ex)
                {
                    // Le devoir reste créé sans barème : le professeur peut le
                    // générer plus tard, ce n'est pas bloquant pour la suite.
                    _logger.LogWarning(ex, "Génération du barème échouée pour le devoir {AssignmentId}", assignment.Id);
                }
            }

            return Ok(new { data = assignment, success = true });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { success = false, error = ex.Message });
        }
    }

    [HttpGet]
    public async Task<IActionResult> GetMine()
    {
        var teacherId = User.GetUserId();
        var assignments = await _service.GetTeacherAssignmentsAsync(teacherId);
        return Ok(new { data = assignments, success = true });
    }

    [HttpGet("{id:entityref}")]
    public async Task<IActionResult> Get([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Assignments) is not { } id) return NotFound();
        var teacherId = User.GetUserId();
        var assignment = await _service.GetAssignmentAsync(teacherId, id);
        return assignment == null ? NotFound(new { success = false, error = "Devoir introuvable." }) : Ok(new { data = assignment, success = true });
    }

    /// <summary>Module 9 : dépose ou remplace le corrigé de référence (texte et/ou fichier), facultatif et modifiable après la création du devoir.</summary>
    [HttpPatch("{id:entityref}/reference-answer")]
    public async Task<IActionResult> SetReferenceAnswer([FromRoute(Name = "id")] string idRef, [FromBody] SetReferenceAnswerRequest request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Assignments) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var assignment = await _service.SetReferenceAnswerAsync(teacherId, id, request.ReferenceAnswerText, request.ReferenceAnswerFileUrl);
            return Ok(new { data = assignment, success = true });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
    }

    /// <summary>Copie papier scannée par le professeur (US-COR-01, flux "upload professeur").</summary>
    [HttpPost("{id:entityref}/submissions")]
    public async Task<IActionResult> UploadSubmission([FromRoute(Name = "id")] string idRef, [FromBody] TeacherUploadSubmissionRequestDto request)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Assignments) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var submission = await _service.TeacherUploadSubmissionAsync(teacherId, id, request);
            return Ok(new { data = submission, success = true });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { success = false, error = ex.Message }); }
    }

    /// <summary>
    /// Copie papier scannée téléversée par le professeur (07/12/2026) : avant, il devait coller
    /// l'adresse d'un fichier déjà en ligne. Fichier dans le bucket privé, supprimé si l'import
    /// est refusé (élève hors de la classe, devoir d'un autre professeur).
    /// </summary>
    [HttpPost("{id:entityref}/submissions/file")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(SubmissionFiles.MaxBytes + 1024 * 1024)]
    public async Task<IActionResult> UploadSubmissionFile([FromRoute(Name = "id")] string idRef, IFormFile? file, [FromForm] int studentId, [FromForm] string? content)
    {
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Assignments) is not { } id) return NotFound();
        if (studentId <= 0) return BadRequest(new { success = false, error = "Choisis l'élève." });
        if (SubmissionFiles.Validate(file) is { } invalid) return BadRequest(new { success = false, error = invalid });
        if (_storage == null) return StatusCode(503, new { success = false, error = "Stockage indisponible." });

        var teacherId = User.GetUserId();
        string url;
        try { url = await SubmissionFiles.PutAsync(_storage, file!, id, studentId, HttpContext.RequestAborted); }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Envoi de la copie scannée impossible (devoir {AssignmentId})", id);
            return StatusCode(500, new { success = false, error = "Envoi du fichier impossible, réessaie." });
        }

        try
        {
            var submission = await _service.TeacherUploadSubmissionAsync(teacherId, id, new TeacherUploadSubmissionRequestDto
            {
                StudentId = studentId,
                Content = string.IsNullOrWhiteSpace(content) ? null : content.Trim(),
                FileUrl = url,
            });
            return Ok(new { data = submission, success = true });
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException)
        {
            try { await _storage.DeleteAsync(url); } catch { /* fichier orphelin sans conséquence */ }
            return ex is KeyNotFoundException
                ? NotFound(new { success = false, error = ex.Message })
                : BadRequest(new { success = false, error = ex.Message });
        }
    }

    /// <summary>Alertes de similarité entre copies pour ce devoir (US-COR-03).</summary>
    [HttpGet("{id:entityref}/similarity")]
    public async Task<IActionResult> GetSimilarity([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveRefAsync(idRef, db => db.Assignments) is not { } id) return NotFound();
        try
        {
            var teacherId = User.GetUserId();
            var pairs = await _service.GetSimilarityAsync(teacherId, id);
            return Ok(new { data = pairs, success = true });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
    }

    [HttpPost("similarity/dismiss")]
    public async Task<IActionResult> DismissSimilarity([FromBody] DismissSimilarityRequest request)
    {
        var teacherId = User.GetUserId();
        try
        {
            await _service.DismissSimilarityAsync(teacherId, request.SubmissionAId, request.SubmissionBId);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { success = false, error = ex.Message }); }
        return Ok(new { success = true });
    }
}

public record DismissSimilarityRequest(int SubmissionAId, int SubmissionBId);
public record SetReferenceAnswerRequest(string? ReferenceAnswerText, string? ReferenceAnswerFileUrl);
