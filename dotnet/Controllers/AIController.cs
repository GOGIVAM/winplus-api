using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Services.Entitlements;
using Microsoft.Extensions.DependencyInjection;

using Backend.Utils;

namespace Backend.Controllers;

[ApiController]
    [Route("api/ai")]
    [Authorize]
    public class AIController : ControllerBase
    {
        private readonly IAIService _aiService;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<AIController> _logger;
        private readonly ApplicationDbContext _db;
        private readonly IFastApiClient _fastApiClient;

        public AIController(IAIService aiService, IHttpClientFactory httpClientFactory, ILogger<AIController> logger, ApplicationDbContext db, IFastApiClient fastApiClient)
        {
            _aiService = aiService ?? throw new ArgumentNullException(nameof(aiService));
            _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _fastApiClient = fastApiClient ?? throw new ArgumentNullException(nameof(fastApiClient));
        }

        /// <summary>Lot 9.7b : porte des fonctions IA hors chat (droit + budget de tokens).</summary>
        private IAiFeatureGate Gate => HttpContext.RequestServices.GetRequiredService<IAiFeatureGate>();

        private int GetCurrentUserId()
        {
            var claim = User.FindFirst("userId") ?? User.FindFirst("sub") ?? User.FindFirst(ClaimTypes.NameIdentifier);
            if (claim == null || !int.TryParse(claim.Value, out var id))
                throw new UnauthorizedAccessException("Invalid user token");
            return id;
        }

        /// <summary>
        /// Module 23 : l'utilisateur ciblé vient du corps de la requête. Tant que
        /// ces proxys renvoyaient un objet vide, cela restait sans effet ; ils
        /// relaient désormais des données réelles, donc on vérifie le droit de
        /// lecture : soi-même, un administrateur, ou un parent lié (lien accepté),
        /// cas de l'onglet enfant du tableau de bord parent (Parent.tsx).
        /// </summary>
        private async Task<bool> CanReadUserDataAsync(int targetUserId)
        {
            int me;
            try { me = GetCurrentUserId(); }
            catch (UnauthorizedAccessException) { return false; }

            if (me == targetUserId) return true;
            if (User.IsInRole("admin") || string.Equals(User.FindFirst("role")?.Value, "admin", StringComparison.OrdinalIgnoreCase))
                return true;

            return await _db.ParentStudentLinks.AnyAsync(l =>
                l.ParentId == me && l.StudentId == targetUserId && l.Status == "accepted");
        }

        /// <summary>Relaie tel quel le code et le corps JSON renvoyés par Python.</summary>
        private IActionResult RelayPython(int statusCode, string? body)
        {
            if (body == null)
                return StatusCode(statusCode, new { message = "Service IA indisponible" });
            return new ContentResult { Content = body, ContentType = "application/json", StatusCode = statusCode };
        }

        /// <summary>
        /// POST /api/ai/recommend  recommandations personnalisées (StudentRecommendations.tsx).
        /// Module 23 : Python (app.py::recommend_subjects) attend user_id et limit
        /// en PARAMÈTRES D'URL ; .NET les envoyait dans le corps, d'où un 422
        /// permanent masqué par une liste vide. La réponse Python (subject_id,
        /// title, category…) est celle que lit déjà le front : elle est relayée
        /// brute, comme GET /api/ai/learning-path/{userId}.
        /// </summary>
        [HttpPost("recommend")]
        [ProducesResponseType(200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        [ProducesResponseType(403)]
        public async Task<IActionResult> GetRecommendations([FromBody] RecommendationRequest request)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);
            if (request.UserId <= 0)
                return BadRequest(new { message = "Invalid user ID" });
            if (!await CanReadUserDataAsync(request.UserId))
                return StatusCode(403, new { message = "Accès refusé à ces données." });

            var (statusCode, body) = await _fastApiClient.PostRawJsonAsync(
                $"/api/recommend?user_id={request.UserId}&limit={request.NumberOfRecommendations}", null);
            if (statusCode is < 200 or >= 300)
                _logger.LogWarning("Recommandations WinAI en échec pour {UserId} : HTTP {Status} {Body}", request.UserId, statusCode, body);
            return RelayPython(statusCode, body);
        }

        /// <summary>
        /// POST /api/ai/analyze-progress  analyse de progression (StudentProgress,
        /// AnalysisChart, onglet enfant du parent). Module 23 : même défaut de
        /// transport que /recommend (user_id attendu en paramètre d'URL). Python
        /// répond 404 avec un message quand l'élève n'a encore aucune inscription :
        /// ce 404 est relayé tel quel, les écrans l'affichent en état d'échec au
        /// lieu d'une analyse vide présentée comme réelle.
        /// </summary>
        [HttpPost("analyze-progress")]
        [ProducesResponseType(200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        [ProducesResponseType(403)]
        [ProducesResponseType(404)]
        public async Task<IActionResult> AnalyzeProgress([FromBody] ProgressAnalysisRequest request)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);
            if (request.UserId <= 0)
                return BadRequest(new { message = "Invalid user ID" });
            if (!await CanReadUserDataAsync(request.UserId))
                return StatusCode(403, new { message = "Accès refusé à ces données." });

            var (statusCode, body) = await _fastApiClient.PostRawJsonAsync(
                $"/api/analyze-progress?user_id={request.UserId}", null);
            if (statusCode is < 200 or >= 300 && statusCode != 404)
                _logger.LogWarning("Analyse de progression WinAI en échec pour {UserId} : HTTP {Status} {Body}", request.UserId, statusCode, body);
            return RelayPython(statusCode, body);
        }

        // "generate-quiz" a été retiré : chemin non branché à l'UI (ni
        // catalogService.generateQuiz côté front) et strictement moins
        // complet que POST /quizzes/me/generate (QuizService.GenerateAIQuizAsync)
        // qui persiste le quiz, le rend rejouable/notable, et personnalise via
        // les vraies erreurs récentes de l'élève plutôt qu'un simple subjectId.

        // Module 23 : GET /api/ai/performance a été retiré. Il appelait
        // /api/get-performance, route qui n'existe pas côté Python (404
        // permanent masqué par des métriques à zéro), et aucun écran web ni
        // mobile ne l'appelait (seules deux méthodes de service jamais utilisées).

        /// <summary>
        /// POST /api/ai/personalized-path. Module 23 : renvoyait un succès avec
        /// zéro semaine (objet .NET sans correspondance avec la réponse Python).
        /// Renvoie désormais les phases réellement calculées, ou une erreur
        /// explicite si Python n'a pas pu produire de parcours.
        /// </summary>
        [HttpPost("personalized-path")]
        [ProducesResponseType(typeof(LearningPathResponse), 200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        [ProducesResponseType(403)]
        [ProducesResponseType(502)]
        public async Task<IActionResult> GeneratePersonalizedPath([FromBody] LearningPathRequest request)
        {
            if (!ModelState.IsValid)
                return BadRequest(ModelState);
            if (!await CanReadUserDataAsync(request.UserId))
                return StatusCode(403, new { message = "Accès refusé à ces données." });

            try
            {
                var response = await _aiService.GeneratePersonalizedPathAsync(
                    request.UserId,
                    request.GoalSubject,
                    request.TimeframeWeeks,
                    request.AvailableHoursPerWeek);

                if (response == null)
                    return StatusCode(502, new { message = "WinAI n'a pas pu calculer de parcours pour le moment (données insuffisantes ou service indisponible)." });

                return Ok(response);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
        }

        /// <summary>
        /// GET /api/ai/learning-path/{userId}
        /// Cette route n'existait pas (le frontend appelait déjà cette URL,
        /// d'où un 404 systématique au clic sur « Mon parcours »). Passthrough
        /// brut vers FastAPI plutôt qu'un appel à GeneratePersonalizedPathAsync :
        /// ce dernier désérialise dans LearningPathResponse (weeks/goalSubject),
        /// alors que le composant LearningPath.tsx attend le JSON natif de
        /// GET /api/learning-path/{user_id} côté Python (phases,
        /// learning_velocity, estimated_end_date, recommendations.*)  deux
        /// formes incompatibles. Passer par le DTO C# renvoyait un objet vide
        /// de son point de vue, d'où le crash "Cannot read properties of
        /// undefined (reading 'length')" une fois le 404 corrigé.
        /// </summary>
        [HttpGet("learning-path/{userId:entityref}")]
        [ProducesResponseType(200)]
        [ProducesResponseType(404)]
        [ProducesResponseType(500)]
        public async Task<IActionResult> GetLearningPath([FromRoute(Name = "userId")] string userIdRef)
        {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(userIdRef) is not { } userId) return NotFound();
            // Données d'un élève : lui, ses parents liés ou l'administration.
            if (!await CanReadUserDataAsync(userId))
                return StatusCode(403, new { message = "Accès refusé à ces données." });
            var (statusCode, body) = await _fastApiClient.GetRawJsonAsync($"/api/learning-path/{userId}");
            if (body == null)
                return StatusCode(statusCode, new { message = "Service IA indisponible" });

            // Relaie le code (200, ou 404 « pas encore assez de données » avec
            // son detail exploitable côté frontend) et le corps tels quels.
            return new ContentResult { Content = body, ContentType = "application/json", StatusCode = statusCode };
        }

        /// <summary>
        /// GET /api/ai/recommendations/{id}  contenus proches d'un sujet
        /// (SubjectDetailsPage, « Sujets similaires »).
        /// Module 23 : l'identifiant du SUJET était passé comme identifiant
        /// d'UTILISATEUR à la recommandation personnalisée. On appelle désormais
        /// la route Python prévue pour ce cas, GET /api/recommendations/{subject_id}.
        /// Python exige un jeton : pour un visiteur anonyme, l'échec est relayé et
        /// la page (Promise.allSettled) garde les sujets similaires calculés par .NET.
        /// </summary>
        [HttpGet("recommendations/{id}")]
        [AllowAnonymous]
        [ProducesResponseType(200)]
        [ProducesResponseType(400)]
        public async Task<IActionResult> GetRecommendationsById(
            [FromRoute] int id,
            [FromQuery] int count = 5)
        {
            if (id <= 0)
                return BadRequest(new { message = "Invalid subject ID" });

            var limit = Math.Clamp(count, 1, 20);
            var (statusCode, body) = await _fastApiClient.GetRawJsonAsync($"/api/recommendations/{id}?limit={limit}");
            if (statusCode is < 200 or >= 300 && statusCode is not (401 or 403))
                _logger.LogWarning("Recommandations par sujet WinAI en échec pour {SubjectId} : HTTP {Status} {Body}", id, statusCode, body);
            return RelayPython(statusCode, body);
        }

        /// <summary>
        /// GET /api/ai/success-prediction/{userId}
        /// Proxy → Python /api/success-prediction/{userId}
        /// </summary>
        [HttpGet("success-prediction/{userId:entityref}")]
        public async Task<IActionResult> GetSuccessPrediction([FromRoute(Name = "userId")] string userIdRef, CancellationToken ct)
        {
        // Plan UUID : l'entier ou l'identifiant public est accepté ; le contrôle d'accès qui suit est inchangé.
        if (await HttpContext.ResolveUserRefAsync(userIdRef) is not { } userId) return NotFound();
            if (!await CanReadUserDataAsync(userId))
                return StatusCode(403, new { message = "Accès refusé à ces données." });
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                var httpClient = _httpClientFactory.CreateClient("FastApiClient");
                using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/success-prediction/{userId}");
                // Forward the user's JWT so FastAPI can validate it (shared secret)
                if (Request.Headers.TryGetValue("Authorization", out var auth))
                    req.Headers.TryAddWithoutValidation("Authorization", (string?)auth);
                var res = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                var content = await res.Content.ReadAsStringAsync(cts.Token);
                if (!res.IsSuccessStatusCode)
                {
                    _logger.LogWarning("FastAPI success-prediction returned {Status} for user {UserId}", res.StatusCode, userId);
                    return StatusCode((int)res.StatusCode, content);
                }
                return Content(content, "application/json");
            }
            catch (OperationCanceledException)
            {
                return StatusCode(504, new { message = "Le service IA ne répond pas." });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erreur success-prediction pour userId {UserId}", userId);
                return StatusCode(503, new { message = "Service IA temporairement indisponible." });
            }
        }

        /// <summary>
        /// POST /api/ai/predict-success
        /// Prédire le succès de l'utilisateur pour un sujet
        /// </summary>
        [HttpPost("predict-success")]
        [ProducesResponseType(typeof(object), 200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        [ProducesResponseType(500)]
        public async Task<IActionResult> PredictSuccess([FromBody] PredictSuccessRequest request)
        {
            try
            {
                if (!ModelState.IsValid)
                    return BadRequest(ModelState);

                // Pour l'instant, retourner une réponse simulée
                var response = new
                {
                    subjectId = request.SubjectId,
                    successProbability = new Random().NextDouble(),
                    recommendation = "Êtes-vous prêt à apprendre ce sujet ?",
                    estimatedHours = new Random().Next(10, 100)
                };

                return Ok(response);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error: {ex.Message}");
                return StatusCode(500, new { message = "An error occurred" });
            }
        }

        /// <summary>
        /// POST /api/ai/study-plan
        /// Générer un plan d'étude personnalisé
        /// </summary>
        [HttpPost("study-plan")]
        [ProducesResponseType(typeof(LearningPathResponse), 200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        [ProducesResponseType(500)]
        public async Task<IActionResult> GenerateStudyPlan([FromBody] StudyPlanRequest request)
        {
            try
            {
                if (!ModelState.IsValid)
                    return BadRequest(ModelState);

                if (!await CanReadUserDataAsync(request.UserId))
                    return StatusCode(403, new { message = "Accès refusé à ces données." });

                // Lot 9.7b (18.17) : droit ai.feature.study_plan, débité sur le budget de celui qui demande.
                var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiStudyPlan);
                if (!ticket.Allowed) return ticket.Refusal!;

                var response = await _aiService.GeneratePersonalizedPathAsync(
                    request.UserId,
                    request.SubjectName,
                    request.DurationWeeks,
                    request.HoursPerWeek);
                await Gate.CompleteAsync(ticket, response != null);

                // Module 23 : plus de parcours vide présenté comme un succès.
                if (response == null)
                    return StatusCode(502, new { message = "WinAI n'a pas pu calculer de plan d'étude pour le moment (données insuffisantes ou service indisponible)." });

                return Ok(response);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error: {ex.Message}");
                return StatusCode(500, new { message = "An error occurred" });
            }
        }

        // POST /api/ai/chat n'existe plus : l'attribut [HttpPost("chat")], resté d'une ancienne méthode, était posé
        // sur ExplainError, si bien que /api/ai/chat lançait l'explication d'erreur (25/11/2026). Le chat passe
        // par /api/chatbot/stream et /api/chatbot/message.
        /// <summary>
        /// POST /api/ai/explain-error
        /// Streaming proxy → Python /api/quiz/explain-error
        /// Retourne un flux SSE avec l'explication pédagogique WinAI.
        /// </summary>
        [HttpPost("explain-error")]
        public async Task ExplainError([FromBody] ExplainErrorRequest request, CancellationToken cancellationToken)
        {
            if (!ModelState.IsValid)
            {
                Response.StatusCode = 400;
                return;
            }

            // Lot 9.7b (18.17) : droit ai.feature.error_explain, débité sur le
            // budget WinAI (flux : estimation sur la réponse servie).
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiErrorExplain, cancellationToken);
            if (!ticket.Allowed)
            {
                await ticket.Refusal!.ExecuteResultAsync(ControllerContext);
                return;
            }
            var relayedChars = 0;
            var observedTokens = 0;

            Response.ContentType = "text/event-stream";
            Response.Headers["Cache-Control"] = "no-cache";
            Response.Headers["X-Accel-Buffering"] = "no";

            var body = new
            {
                question_text  = request.QuestionText,
                wrong_answer   = request.WrongAnswer,
                correct_answer = request.CorrectAnswer,
                subject        = request.Subject,
                level          = request.Level,
            };

            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var fastApiReq = new HttpRequestMessage(HttpMethod.Post, "/api/quiz/explain-error");
            fastApiReq.Content = JsonContent.Create(body);

            var authHeader = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(authHeader))
                fastApiReq.Headers.TryAddWithoutValidation("Authorization", authHeader);

            try
            {
                using var fastApiRes = await httpClient.SendAsync(
                    fastApiReq, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (!fastApiRes.IsSuccessStatusCode)
                {
                    _logger.LogError("FastAPI explain-error returned {Status}", fastApiRes.StatusCode);
                    await Response.WriteAsync("data: {\"error\": \"AI service unavailable\"}\n\ndata: [DONE]\n\n", cancellationToken);
                    await Response.Body.FlushAsync(cancellationToken);
                    return;
                }

                using var stream = await fastApiRes.Content.ReadAsStreamAsync(cancellationToken);
                using var reader = new System.IO.StreamReader(stream);

                while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(cancellationToken);
                    if (line == null) break;
                    if (line.Contains("\"usage_final\""))
                    {
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(line.StartsWith("data: ") ? line[6..] : line);
                            if (doc.RootElement.TryGetProperty("tokens_used", out var tk) && tk.TryGetInt32(out var n)) observedTokens = n;
                        }
                        catch (System.Text.Json.JsonException) { }
                        continue;
                    }
                    if (line.StartsWith("data: ")) relayedChars += line.Length - 6;
                    await Response.WriteAsync(line + "\n", cancellationToken);
                    await Response.Body.FlushAsync(cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("explain-error stream cancelled");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "explain-error stream proxy error");
                try
                {
                    await Response.WriteAsync("data: {\"error\": \"Stream error\"}\n\ndata: [DONE]\n\n");
                    await Response.Body.FlushAsync(CancellationToken.None);
                }
                catch { }
            }
            finally
            {
                await Gate.CompleteAsync(ticket, relayedChars > 0, AiUsagePolicy.ProvisionalTokensPerMessage + relayedChars / AiUsagePolicy.CharsPerTokenEstimate, observedTokens);
            }
        }

        /// <summary>
        /// GET /api/ai/study-habits
        /// Récupérer les habitudes d'étude de l'utilisateur
        /// </summary>
        [HttpGet("study-habits")]
        [ProducesResponseType(typeof(StudyHabitsResponse), 200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        [ProducesResponseType(500)]
        public async Task<IActionResult> GetStudyHabits([FromQuery] int userId = 0)
        {
            try
            {
                // Pour l'instant, retourner une réponse simulée
                var response = new StudyHabitsResponse
                {
                    AverageDailyHours = 2.5,
                    PreferredStudyTime = "Evening",
                    MostActiveDay = "Wednesday",
                    CompletionRate = 0.85,
                    LastStudySession = DateTime.UtcNow.AddDays(-1)
                };

                return Ok(response);
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error: {ex.Message}");
                return StatusCode(500, new { message = "An error occurred" });
            }
        }

        /// <summary>
        /// POST /api/ai/exam-coach/generate
        /// Proxy → Python /api/exam-coach/generate
        /// </summary>
        [HttpPost("exam-coach/generate")]
        public async Task<IActionResult> ExamCoachGenerate([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiExamCoach, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/exam-coach/generate");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            var content = await res.Content.ReadAsStringAsync(ct);
            return Content(content, "application/json");
        }

        /// <summary>
        /// POST /api/ai/exam-coach/recalibrate
        /// Proxy → Python /api/exam-coach/recalibrate
        /// </summary>
        [HttpPost("exam-coach/recalibrate")]
        public async Task<IActionResult> ExamCoachRecalibrate([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiExamCoach, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/exam-coach/recalibrate");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            var content = await res.Content.ReadAsStringAsync(ct);
            return Content(UnwrapPythonData(content), "application/json");
        }

        /// <summary>
        /// GET /api/ai/exam-coach/today
        /// Proxy → Python /api/exam-coach/today/{userId}
        /// </summary>
        [HttpGet("exam-coach/today")]
        public async Task<IActionResult> ExamCoachToday([FromQuery] int userId, CancellationToken ct)
        {
            if (!await CanReadUserDataAsync(userId))
                return StatusCode(403, new { message = "Accès refusé à ces données." });
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiExamCoach, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/exam-coach/today/{userId}");
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            var content = await res.Content.ReadAsStringAsync(ct);
            return Content(UnwrapPythonData(content), "application/json");
        }

        /// <summary>
        /// POST /api/ai/feedback/recommendation
        /// Stocke le feedback utilisateur sur une recommandation (not_interested / already_seen).
        /// La prochaine génération de recommandations exclura ces sujets.
        /// </summary>
        [HttpPost("feedback/recommendation")]
        [ProducesResponseType(200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        public async Task<IActionResult> PostRecommendationFeedback([FromBody] RecommendationFeedbackDto request)
        {
            try
            {
                int userId;
                try { userId = GetCurrentUserId(); }
                catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }

                if (request.SubjectId <= 0)
                    return BadRequest(new { message = "SubjectId must be > 0" });

                var validTypes = new[] { "not_interested", "already_seen" };
                if (!validTypes.Contains(request.Feedback))
                    return BadRequest(new { message = "Invalid feedback type" });

                var existing = await _db.RecommendationFeedbacks
                    .FirstOrDefaultAsync(f => f.UserId == userId && f.SubjectId == request.SubjectId);

                if (existing != null)
                {
                    existing.FeedbackType = request.Feedback;
                    existing.Context      = request.Context ?? "dashboard";
                    existing.CreatedAt    = DateTime.UtcNow;
                }
                else
                {
                    _db.RecommendationFeedbacks.Add(new RecommendationFeedback
                    {
                        UserId       = userId,
                        SubjectId    = request.SubjectId,
                        FeedbackType = request.Feedback,
                        Context      = request.Context ?? "dashboard",
                    });
                }

                await _db.SaveChangesAsync();
                return Ok(new { message = "Feedback recorded" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving recommendation feedback");
                return StatusCode(500, new { message = "An error occurred" });
            }
        }

        /// <summary>
        /// GET /api/ai/health
        /// Vérifie la disponibilité du service Python FastAPI.
        /// Retourne { status: "ok" | "degraded" | "down", latency_ms }.
        /// </summary>
        [HttpGet("health")]
        [AllowAnonymous]
        [ProducesResponseType(typeof(object), 200)]
        public async Task<IActionResult> GetAIHealth(CancellationToken ct)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                var httpClient = _httpClientFactory.CreateClient("FastApiClient");
                using var req = new HttpRequestMessage(HttpMethod.Get, "/health");
                var res = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                sw.Stop();
                var status = res.IsSuccessStatusCode ? "ok" : "degraded";
                return Ok(new { status, latency_ms = sw.ElapsedMilliseconds });
            }
            catch (OperationCanceledException)
            {
                sw.Stop();
                return Ok(new { status = "down", latency_ms = sw.ElapsedMilliseconds });
            }
            catch (Exception ex)
            {
                sw.Stop();
                _logger.LogWarning(ex, "AI health check failed");
                return Ok(new { status = "down", latency_ms = sw.ElapsedMilliseconds });
            }
        }

        /// <summary>
        /// POST /api/ai/predict-grade
        /// Proxy → Python /api/exam-coach/predict-grade
        /// </summary>
        [HttpPost("predict-grade")]
        public async Task<IActionResult> PredictGrade([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/exam-coach/predict-grade");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            var content = await res.Content.ReadAsStringAsync(ct);
            return Content(UnwrapPythonData(content), "application/json");
        }

        /// <summary>
        /// GET /api/ai/micro-intervention
        /// Proxy → Python /api/exam-coach/micro-intervention/{userId}
        /// </summary>
        [HttpGet("micro-intervention")]
        public async Task<IActionResult> GetMicroIntervention([FromQuery] int userId, CancellationToken ct)
        {
            if (!await CanReadUserDataAsync(userId))
                return StatusCode(403, new { message = "Accès refusé à ces données." });
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/exam-coach/micro-intervention/{userId}");
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            var content = await res.Content.ReadAsStringAsync(ct);
            return Content(UnwrapPythonData(content), "application/json");
        }

        /// <summary>
        /// POST /api/ai/memory/upsert
        /// Upsert une entrée de mémoire WinAI pour l'utilisateur courant.
        /// </summary>
        [HttpPost("memory/upsert")]
        public async Task<IActionResult> UpsertMemory([FromBody] UpsertMemoryRequest request)
        {
            try
            {
                int userId;
                try { userId = GetCurrentUserId(); }
                catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }

                var validTypes = new[] { "learning_preference", "understood_topics", "struggling_topics", "exam_context", "motivation_style", "unfinished_topic" };
                if (!validTypes.Contains(request.MemoryType))
                    return BadRequest(new { message = "Invalid memory type" });

                var existing = await _db.UserAIMemories
                    .FirstOrDefaultAsync(m => m.UserId == userId && m.MemoryType == request.MemoryType);

                if (existing != null)
                {
                    existing.Content = request.Content;
                    existing.UpdatedAt = DateTime.UtcNow;
                }
                else
                {
                    _db.UserAIMemories.Add(new UserAIMemory
                    {
                        UserId = userId,
                        MemoryType = request.MemoryType,
                        Content = request.Content,
                    });
                }

                await _db.SaveChangesAsync();
                return Ok(new { message = "Memory saved" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error upserting AI memory");
                return StatusCode(500, new { message = "An error occurred" });
            }
        }

        /// <summary>
        /// Récupère les mémoires persistantes WinAI de l'utilisateur connecté.
        /// GET /api/ai/memory
        /// </summary>
        [HttpGet("memory")]
        [Authorize]
        public async Task<IActionResult> GetMemory()
        {
            try
            {
                var userId = GetCurrentUserId();
                var memories = await _db.UserAIMemories
                    .AsNoTracking()
                    .Where(m => m.UserId == userId)
                    .OrderBy(m => m.MemoryType)
                    .Select(m => new { m.Id, m.MemoryType, m.Content, m.UpdatedAt })
                    .ToListAsync();
                return Ok(memories);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting AI memory for user");
                return StatusCode(500, new { error = "Internal server error" });
            }
        }

        /// <summary>
        /// Crée ou met à jour une mémoire WinAI.
        /// POST /api/ai/memory
        /// Body: { memoryType: string, content: string }
        /// </summary>
        [HttpPost("memory")]
        [Authorize]
        public async Task<IActionResult> UpsertMemoryDirect([FromBody] Backend.Models.DTOs.UpsertMemoryRequest req)
        {
            try
            {
                var userId = GetCurrentUserId();
                var existing = await _db.UserAIMemories
                    .FirstOrDefaultAsync(m => m.UserId == userId && m.MemoryType == req.MemoryType);

                if (existing != null)
                {
                    existing.Content = req.Content;
                    existing.UpdatedAt = DateTime.UtcNow;
                }
                else
                {
                    _db.UserAIMemories.Add(new Backend.Models.Entities.UserAIMemory
                    {
                        UserId = userId,
                        MemoryType = req.MemoryType,
                        Content = req.Content,
                    });
                }

                await _db.SaveChangesAsync();
                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error upserting AI memory");
                return StatusCode(500, new { error = "Internal server error" });
            }
        }

        /// <summary>
        /// Supprime une mémoire WinAI par type.
        /// DELETE /api/ai/memory/{type}
        /// </summary>
        [HttpDelete("memory/{type}")]
        [Authorize]
        public async Task<IActionResult> DeleteMemory(string type)
        {
            try
            {
                var userId = GetCurrentUserId();
                var memory = await _db.UserAIMemories
                    .FirstOrDefaultAsync(m => m.UserId == userId && m.MemoryType == type);

                if (memory == null) return NotFound(new { error = "Mémoire introuvable" });

                _db.UserAIMemories.Remove(memory);
                await _db.SaveChangesAsync();
                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting AI memory");
                return StatusCode(500, new { error = "Internal server error" });
            }
        }

        /// <summary>
        /// POST /api/ai/adaptive-quiz → Python POST /api/adaptive-quiz.
        /// Module 25 : QuizHubMain.tsx (pythonAI.generateAdaptiveQuiz) appelait
        /// cette route, qui n'existait pas côté .NET : 404 systématique sur le
        /// bouton « Quiz adaptatif ». Relais brut, comme /ai/learning-path.
        /// user_id est imposé à l'utilisateur connecté : Python s'en sert pour
        /// lire les lacunes réelles de l'élève, il ne doit pas pouvoir viser un autre compte.
        /// </summary>
        [HttpPost("adaptive-quiz")]
        [ProducesResponseType(200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        public async Task<IActionResult> GenerateAdaptiveQuiz([FromBody] System.Text.Json.Nodes.JsonObject body)
        {
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();

            // Lot 9.7b (18.17) : droit ai.feature.adaptive_quiz, débité sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiAdaptiveQuiz);
            if (!ticket.Allowed) return ticket.Refusal!;
            var (statusCode, content) = await _fastApiClient.PostRawJsonAsync("/api/adaptive-quiz", body);
            await Gate.CompleteAsync(ticket, statusCode is >= 200 and < 300);
            if (statusCode is < 200 or >= 300)
                _logger.LogWarning("Quiz adaptatif WinAI en échec : HTTP {Status} {Body}", statusCode, content);
            return RelayPython(statusCode, content);
        }

        /// <summary>
        /// POST /api/ai/learning-style → Python POST /api/learning-style.
        /// Module 25 : LearningStyleQuiz.tsx appelait cette route inexistante et
        /// retombait en silence sur un calcul local, qui renvoyait toujours
        /// « lecteur/scripteur » (lettre V/A/R/K comparée à des noms de styles).
        /// </summary>
        [HttpPost("learning-style")]
        [ProducesResponseType(200)]
        [ProducesResponseType(400)]
        [ProducesResponseType(401)]
        public async Task<IActionResult> AnalyzeLearningStyle([FromBody] System.Text.Json.Nodes.JsonObject body)
        {
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });

            var (statusCode, content) = await _fastApiClient.PostRawJsonAsync("/api/learning-style", body);
            if (statusCode is < 200 or >= 300)
                _logger.LogWarning("Analyse de style d'apprentissage WinAI en échec : HTTP {Status} {Body}", statusCode, content);
            return RelayPython(statusCode, content);
        }

        /// <summary>
        /// POST /api/ai/study-session/generate
        /// Proxy → Python /api/study-session/generate
        /// </summary>
        [HttpPost("study-session/generate")]
        public async Task<IActionResult> StudySessionGenerate([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiStudySession, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/study-session/generate");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            var content = await res.Content.ReadAsStringAsync(ct);
            return Content(UnwrapPythonData(content), "application/json");
        }

        /// <summary>
        /// POST /api/ai/study-session/complete
        /// Proxy → Python /api/study-session/complete, qui insère déjà la
        /// ligne StudySessions (table partagée par les deux services  voir
        /// python/database.py, StudySession.__tablename__ = 'StudySessions').
        /// Pas de double écriture ici : elle créerait une ligne en double à
        /// chaque session terminée.
        /// </summary>
        [HttpPost("study-session/complete")]
        public async Task<IActionResult> StudySessionComplete([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/study-session/complete");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            var content = await res.Content.ReadAsStringAsync(ct);
            return Content(content, "application/json");
        }

        /// <summary>
        /// POST /api/ai/study-session/phase2/quiz  Module 32 (lot 6).
        /// Proxy → Python /api/study-session/phase2/quiz. Avant ce module, ce
        /// relais n'existait pas du tout : la phase 2 (quiz interactif),
        /// pourtant écrite et testée côté Python, était inatteignable depuis
        /// le web. Même patron exact que StudySessionGenerate ci-dessus :
        /// même relais de jeton, même gestion d'erreur.
        /// </summary>
        [HttpPost("study-session/phase2/quiz")]
        public async Task<IActionResult> StudySessionPhase2Quiz([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiStudySession, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/study-session/phase2/quiz");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            var content = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                return StatusCode((int)res.StatusCode, content);
            return Content(content, "application/json");
        }

        /// <summary>
        /// POST /api/ai/study-session/phase3/summary  Module 32 (lot 6).
        /// Proxy → Python /api/study-session/phase3/summary. Même raison
        /// d'être que le relais phase2 ci-dessus : aucun relais n'existait.
        /// </summary>
        [HttpPost("study-session/phase3/summary")]
        public async Task<IActionResult> StudySessionPhase3Summary([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiStudySession, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/study-session/phase3/summary");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            var content = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                return StatusCode((int)res.StatusCode, content);
            return Content(content, "application/json");
        }

        /// <summary>
        /// GET /api/ai/study-session/history  Module 32 (lot 6).
        /// Proxy → Python /api/study-session/history/{userId}. Jusqu'ici
        /// aucun relais : l'écran n'avait aucun moyen d'afficher les sessions
        /// passées. userId pris du jeton authentifié (jamais depuis un
        /// paramètre client), pour qu'un élève ne puisse jamais lire
        /// l'historique d'un autre en changeant l'id dans l'URL.
        /// </summary>
        [HttpGet("study-session/history")]
        public async Task<IActionResult> StudySessionHistory(CancellationToken ct)
        {
            var userId = GetCurrentUserId();
            var httpClient = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"/api/study-session/history/{userId}");
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await httpClient.SendAsync(req, ct);
            var content = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                return StatusCode((int)res.StatusCode, content);
            return Content(UnwrapPythonData(content), "application/json");
        }

        /// Extracts the inner `data` field from Python's { success, data } response envelope.
        private static string UnwrapPythonData(string raw)
        {
            try
            {
                var doc = System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(raw);
                if (doc.TryGetProperty("data", out var data))
                    return data.GetRawText();
            }
            catch { }
            return raw;
        }

        // ── Feature 1a  POST /api/ai/generate-quiz-questions ─────────────────
        // Manquant jusqu'ici : ContentPublishFlow.tsx (WinAI, création de
        // contenu par un professeur) appelle déjà cette route côté frontend,
        // mais seules les Features 1b/1c et les routes /teacher/* avaient leur
        // proxy .NET  chaque génération de QCM échouait donc en 404.

        /// <summary>Génère 10 QCM calibrés (matière/niveau/thème) pour la création de contenu par un professeur</summary>
        [HttpPost("generate-quiz-questions")]
        public async Task<IActionResult> GenerateQuizQuestions([FromBody] object body, CancellationToken ct)
        {
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiQuizGeneration, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var client = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/generate-quiz-questions");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await client.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            return Content(await res.Content.ReadAsStringAsync(ct), "application/json");
        }

        // ── Feature 1b  POST /api/ai/optimize-title ──────────────────────────

        /// <summary>Optimisation SEO du titre d'un contenu par WinAI</summary>
        [HttpPost("optimize-title")]
        public async Task<IActionResult> OptimizeTitle([FromBody] object body, CancellationToken ct)
        {
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiTeacherAssist, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var client = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/optimize-title");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await client.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            return Content(await res.Content.ReadAsStringAsync(ct), "application/json");
        }

        // ── Feature 1c  POST /api/ai/generate-description ───────────────────

        /// <summary>Génère une description catalogue 2-3 phrases par WinAI</summary>
        [HttpPost("generate-description")]
        public async Task<IActionResult> GenerateDescription([FromBody] object body, CancellationToken ct)
        {
            // Lot 9.7b (18.17) : fonction activable par plan, débitée sur le budget WinAI.
            var ticket = await Gate.BeginAsync(GetCurrentUserId(), EntitlementCatalog.AiTeacherAssist, ct);
            if (!ticket.Allowed) return ticket.Refusal!;
            var client = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/generate-description");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await client.SendAsync(req, ct);
            await Gate.CompleteAsync(ticket, res.IsSuccessStatusCode, observedTokens: IAiFeatureGate.TokensOf(res));
            return Content(await res.Content.ReadAsStringAsync(ct), "application/json");
        }

        // ── Smart AI cross-compte ─────────────────────────────────────────────

        /// <summary>POST /api/ai/summarize-notifications  résumé bullet-points via DeepSeek</summary>
        [HttpPost("summarize-notifications")]
        public async Task<IActionResult> SummarizeNotifications([FromBody] object body, CancellationToken ct)
        {
            var client = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/summarize-notifications");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await client.SendAsync(req, ct);
            return Content(await res.Content.ReadAsStringAsync(ct), "application/json");
        }

        /// <summary>POST /api/ai/content-fit-analysis  adéquation contenu/profil utilisateur</summary>
        [HttpPost("content-fit-analysis")]
        public async Task<IActionResult> ContentFitAnalysis([FromBody] System.Text.Json.Nodes.JsonObject body, CancellationToken ct)
        {
            // Audit des accès du 28/11/2026 : user_id venait du client et Python
            // lisait ou écrivait les données de ce compte. Il est imposé ici.
            if (body == null) return BadRequest(new { message = "Corps de requête manquant" });
            body["user_id"] = GetCurrentUserId();
            var client = _httpClientFactory.CreateClient("FastApiClient");
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/content-fit-analysis");
            req.Content = JsonContent.Create(body);
            var auth = HttpContext.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(auth)) req.Headers.TryAddWithoutValidation("Authorization", auth);
            var res = await client.SendAsync(req, ct);
            return Content(await res.Content.ReadAsStringAsync(ct), "application/json");
        }
    }
