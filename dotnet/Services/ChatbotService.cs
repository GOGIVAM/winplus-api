using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Backend.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Net.Http.Json;
using System.Text.Json;

namespace Backend.Services;

/// <summary>
/// Interface pour le service Chatbot
/// </summary>
public interface IChatbotService
{
    /// <param name="quotaReservationId">
    /// Identifiant de la réserve de quota posée par l'appelant
    /// (AiQuotaService.CheckAndReserveAsync), transmis à FastAPI /chat qui
    /// l'exige depuis la décision 10.4.
    /// </param>
    Task<ChatResponse> SendMessageAsync(int userId, SendMessageRequest request, string? quotaReservationId = null);
    Task<ConversationResponse> CreateConversationAsync(int userId, CreateConversationRequest request);
    Task<PaginatedConversationsResponse> GetConversationsAsync(int userId, int page, int pageSize);
    Task<ConversationDetailResponse?> GetConversationByIdAsync(int userId, int conversationId);
    Task<ConversationResponse?> UpdateConversationAsync(int userId, int conversationId, UpdateConversationRequest request);
    Task<bool> DeleteConversationAsync(int userId, int conversationId);
    Task<MessageResponse?> AddFeedbackAsync(int userId, int messageId, MessageFeedbackRequest request);
    Task<ChatbotContextResponse?> GetContextAsync(int userId);
    Task<ChatbotContextResponse> SyncContextAsync(int userId, SyncContextRequest request);

    /// <summary>
    /// Profil réel de l'utilisateur pour injection dans le contexte WinAI,
    /// lu en direct (User.Level, Enrollments, CourseEnrollments) plutôt que
    /// depuis ChatbotContext  voir StreamLiveProfileContextAsync pour le
    /// raisonnement complet. Utilisé aussi bien par le chemin REST
    /// (BuildFastApiRequestAsync) que par le chemin streaming (StreamChat).
    /// </summary>
    Task<LiveProfileContext> GetLiveProfileContextAsync(int userId);
}

/// <summary>Profil élève recalculé en direct pour un message donné (jamais depuis une table de synchronisation périmée).</summary>
public record LiveProfileContext(string? Grade, List<EnrolledSubjectDto> EnrolledSubjects, List<EnrolledCourseDto> EnrolledCourses);

/// <summary>
/// Service métier pour le chatbot
/// </summary>
public class ChatbotService : IChatbotService
{
    private readonly IChatbotRepository _repository;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ChatbotService> _logger;
    private readonly IConfiguration _configuration;
    private readonly ApplicationDbContext _db;
    /// <summary>Lot 9.7a (18.2) : température et longueur maximale réglables dans l'admin.</summary>
    private readonly IPlatformSettings? _platformSettings;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public ChatbotService(
        IChatbotRepository repository,
        IHttpClientFactory httpClientFactory,
        ILogger<ChatbotService> logger,
        IConfiguration configuration,
        ApplicationDbContext db,
        IPlatformSettings? platformSettings = null,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _platformSettings = platformSettings;
        _httpContextAccessor = httpContextAccessor;
        _repository = repository;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
        _configuration = configuration;
        _db = db;
    }

    /// <summary>
    /// Formations réellement inscrites, lues en direct dans Enrollments 
    /// utilisé pour RAG (voir services/rag_chat_bridge.py côté Python,
    /// contrôle d'accès aux citations) plutôt que le ChatbotContext
    /// synchronisé, qui reste vide tant que le frontend n'appelle jamais
    /// POST /chatbot/context/sync en pratique.
    /// </summary>
    private async Task<List<EnrolledSubjectDto>> GetRealEnrolledSubjectsAsync(int userId)
    {
        return await _db.Enrollments
            .Where(e => e.UserId == userId)
            .Join(_db.Subjects.Where(s => !s.IsDeleted), e => e.SubjectId, s => s.Id, (e, s) => new EnrolledSubjectDto
            {
                SubjectId = s.Id,
                Title = s.Title,
                Progress = e.ProgressPercentage,
                LastAccessedAt = e.CompletedAt,
            })
            .ToListAsync();
    }

    /// <summary>
    /// Équivalent de GetRealEnrolledSubjectsAsync pour les formations
    /// enseignant (entité Course, distincte de Subject)  nécessaire pour
    /// que RAG filtre correctement l'accès aux citations de leçons
    /// (course_id), pas seulement aux citations de formations (subject_id).
    /// </summary>
    private async Task<List<EnrolledCourseDto>> GetRealEnrolledCoursesAsync(int userId)
    {
        return await _db.CourseEnrollments
            .Where(e => e.UserId == userId && e.IsActive)
            .Join(_db.Courses, e => e.CourseId, c => c.Id, (e, c) => new EnrolledCourseDto
            {
                CourseId = c.Id,
                Title = c.Title,
                Progress = e.ProgressPercent,
                LastAccessedAt = e.LastAccessedAt,
            })
            .ToListAsync();
    }

    /// <summary>
    /// Profil réel de l'utilisateur (niveau + inscriptions), lu en direct.
    /// User.Level est la seule source de vérité pour le niveau scolaire 
    /// ChatbotContext.EducationLevel/Grade (table de synchronisation) n'est
    /// jamais alimenté par le frontend en pratique (POST /chatbot/context/sync
    /// n'envoie que navigation_history), donc rester dépendant de cette table
    /// pour le niveau laissait le profil vide même quand l'utilisateur l'avait
    /// bien renseigné à l'inscription (CompleteProfile.tsx).
    /// </summary>
    public async Task<LiveProfileContext> GetLiveProfileContextAsync(int userId)
    {
        var profileLevel = await _db.Users.Where(u => u.Id == userId).Select(u => u.Level).FirstOrDefaultAsync();
        // Classe choisie dans « Mon programme » (plus précise : série comprise), sinon celle du profil.
        var level = await CurriculumContext.GradeAsync(_db, userId, profileLevel);
        var subjects = await GetRealEnrolledSubjectsAsync(userId);
        var courses = await GetRealEnrolledCoursesAsync(userId);
        return new LiveProfileContext(level, subjects, courses);
    }

    /// <summary>
    /// Envoie un message au chatbot et reçoit une réponse
    /// </summary>
    public async Task<ChatResponse> SendMessageAsync(int userId, SendMessageRequest request, string? quotaReservationId = null)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        
        // Récupérer ou créer la conversation
        Conversation conversation;
        if (request.ConversationId.HasValue)
        {
            conversation = await _repository.GetConversationByIdForUserAsync(request.ConversationId.Value, userId, true)
                ?? throw new InvalidOperationException("Conversation not found");
        }
        else
        {
            // Créer une nouvelle conversation
            conversation = await _repository.CreateConversationAsync(new Conversation
            {
                UserId = userId,
                Title = GenerateConversationTitle(request.Content)
            });
        }

        // Créer le message utilisateur
        var userMessage = await _repository.CreateMessageAsync(new Message
        {
            ConversationId = conversation.Id,
            Role = "user",
            Content = request.Content,
            Attachments = request.Attachments != null ? JsonSerializer.Serialize(request.Attachments) : null
        });

        // Préparer la requête pour FastAPI/DeepSeek
        var messages = await _repository.GetMessagesForConversationAsync(conversation.Id);
        var fastapiRequest = await BuildFastApiRequestAsync(userId, messages, request.IncludeContext);
        var programmeLine = CurriculumContext.Sanitize(request.ProgrammeContext);
        if (programmeLine != null && fastapiRequest.UserContext != null)
            fastapiRequest.UserContext.Objectives = (fastapiRequest.UserContext.Objectives ?? new List<string>()).Append(programmeLine).ToList();
        // Décision 10.4 : FastAPI /chat n'accepte plus un message sans la
        // réserve de quota .NET correspondante (même règle que /stream).
        fastapiRequest.ClientMessageId = quotaReservationId;
        // Lot 9.7b (18.21) : base de connaissance seulement si l'utilisateur a activé le mode.
        fastapiRequest.KnowledgeBase = request.KnowledgeBase;
        // Atelier WinAI : sources choisies (déjà contrôlées par le contrôleur).
        fastapiRequest.SourcesFilter = request.ResolvedSourcesFilter;
        fastapiRequest.SourcesContext = request.ResolvedSourcesContext;
        // Tuteurs recommandés (01/12/2026) : ajoutés à la consigne par le service Python, comme sur /stream.
        // Sans contexte (IncludeContext = false), WinAI ne les voit pas : pas de cartes non plus.
        var tutorsInPrompt = request.ResolvedTutorRequest != null && fastapiRequest.UserContext != null;
        if (tutorsInPrompt)
            fastapiRequest.UserContext!.TutorRequest = request.ResolvedTutorRequest;

        // Appeler FastAPI/DeepSeek
        var fastapiResponse = await CallFastApiServiceAsync(fastapiRequest);
        stopwatch.Stop();

        // Créer le message assistant
        var assistantMessage = await _repository.CreateMessageAsync(new Message
        {
            ConversationId = conversation.Id,
            Role = "assistant",
            Content = fastapiResponse.Content,
            TokensUsed = fastapiResponse.TokensUsed,
            GenerationTimeMs = (int)stopwatch.ElapsedMilliseconds,
            // Cartes des tuteurs recommandés, relues par le site et le mobile (réponse et historique).
            Attachments = tutorsInPrompt && fastapiResponse.Success && request.ResolvedTutorAttachments is { Count: > 0 } cards
                ? JsonSerializer.Serialize(cards) : null,
        });

        _logger.LogInformation(
            "Chat message processed for user {UserId}, conversation {ConversationId}, tokens: {Tokens}, time: {Time}ms",
            userId, conversation.Id, fastapiResponse.TokensUsed, stopwatch.ElapsedMilliseconds);

        return new ChatResponse
        {
            ConversationId = conversation.Id,
            UserMessage = MapToMessageResponse(userMessage),
            AssistantMessage = MapToMessageResponse(assistantMessage),
            TotalTokensUsed = fastapiResponse.TokensUsed,
            // CallFastApiServiceAsync ne lève pas : il renvoie un contenu de
            // repli avec Success = false. Le contrôleur s'en sert pour libérer
            // la réserve de quota (point D, passe 8.10).
            AiServiceSucceeded = fastapiResponse.Success,
            RawCitations = fastapiResponse.Citations,
        };
    }

    /// <summary>
    /// Crée une nouvelle conversation
    /// </summary>
    public async Task<ConversationResponse> CreateConversationAsync(int userId, CreateConversationRequest request)
    {
        var conversation = await _repository.CreateConversationAsync(new Conversation
        {
            UserId = userId,
            Title = request.Title,
            Tags = request.Tags != null ? JsonSerializer.Serialize(request.Tags) : null,
            Metadata = request.Metadata != null ? JsonSerializer.Serialize(request.Metadata) : null
        });

        return MapToConversationResponse(conversation);
    }

    /// <summary>
    /// Récupère les conversations paginées
    /// </summary>
    public async Task<PaginatedConversationsResponse> GetConversationsAsync(int userId, int page, int pageSize)
    {
        var conversations = await _repository.GetConversationsForUserAsync(userId, page, pageSize);
        var totalCount = await _repository.GetConversationCountForUserAsync(userId);
        var totalPages = (int)Math.Ceiling((double)totalCount / pageSize);

        return new PaginatedConversationsResponse
        {
            Conversations = conversations.Select(MapToConversationResponse).ToList(),
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            TotalPages = totalPages,
            HasNextPage = page < totalPages,
            HasPreviousPage = page > 1
        };
    }

    /// <summary>
    /// Récupère une conversation avec ses messages
    /// </summary>
    public async Task<ConversationDetailResponse?> GetConversationByIdAsync(int userId, int conversationId)
    {
        var conversation = await _repository.GetConversationByIdForUserAsync(conversationId, userId, true);
        if (conversation == null)
        {
            return null;
        }

        return new ConversationDetailResponse
        {
            Id = conversation.Id,
            Title = conversation.Title,
            Tags = DeserializeJsonList<string>(conversation.Tags),
            IsActive = conversation.IsActive,
            LastMessageAt = conversation.LastMessageAt,
            MessageCount = conversation.MessageCount,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt,
            Messages = conversation.Messages.Select(MapToMessageResponse).ToList()
        };
    }

    /// <summary>
    /// Met à jour une conversation
    /// </summary>
    public async Task<ConversationResponse?> UpdateConversationAsync(int userId, int conversationId, UpdateConversationRequest request)
    {
        var conversation = await _repository.GetConversationByIdForUserAsync(conversationId, userId);
        if (conversation == null)
        {
            return null;
        }

        if (request.Title != null)
        {
            conversation.Title = request.Title;
        }
        if (request.Tags != null)
        {
            conversation.Tags = JsonSerializer.Serialize(request.Tags);
        }
        if (request.IsActive.HasValue)
        {
            conversation.IsActive = request.IsActive.Value;
        }

        var updated = await _repository.UpdateConversationAsync(conversation);
        return MapToConversationResponse(updated);
    }

    /// <summary>
    /// Supprime une conversation (soft delete)
    /// </summary>
    public async Task<bool> DeleteConversationAsync(int userId, int conversationId)
    {
        return await _repository.DeleteConversationAsync(conversationId, userId);
    }

    /// <summary>
    /// Ajoute un feedback sur un message
    /// </summary>
    public async Task<MessageResponse?> AddFeedbackAsync(int userId, int messageId, MessageFeedbackRequest request)
    {
        var message = await _repository.GetMessageByIdAsync(messageId);
        if (message == null)
        {
            return null;
        }

        // Vérifier que l'utilisateur a accès à cette conversation
        var conversation = await _repository.GetConversationByIdForUserAsync(message.ConversationId, userId);
        if (conversation == null)
        {
            return null;
        }

        message.FeedbackRating = request.Rating;
        message.FeedbackComment = request.Comment;

        var updated = await _repository.UpdateMessageAsync(message);
        _logger.LogInformation(
            "Feedback added for message {MessageId} by user {UserId}: rating={Rating}",
            messageId, userId, request.Rating);

        return MapToMessageResponse(updated);
    }

    /// <summary>
    /// Récupère le contexte utilisateur
    /// </summary>
    public async Task<ChatbotContextResponse?> GetContextAsync(int userId)
    {
        var context = await _repository.GetContextForUserAsync(userId);
        if (context == null)
        {
            return null;
        }

        return MapToChatbotContextResponse(context);
    }

    /// <summary>
    /// Synchronise le contexte utilisateur
    /// </summary>
    public async Task<ChatbotContextResponse> SyncContextAsync(int userId, SyncContextRequest request)
    {
        var context = new ChatbotContext
        {
            UserId = userId,
            EducationLevel = request.EducationLevel,
            Grade = request.Grade,
            UserObjectives = request.Objectives != null ? JsonSerializer.Serialize(request.Objectives) : null,
            EnrolledSubjects = request.EnrolledSubjects != null ? JsonSerializer.Serialize(request.EnrolledSubjects) : null,
            RecentActivity = request.RecentActivity != null ? JsonSerializer.Serialize(request.RecentActivity) : null,
            NavigationHistory = request.NavigationHistory != null ? JsonSerializer.Serialize(request.NavigationHistory) : null,
            Preferences = request.Preferences != null ? JsonSerializer.Serialize(request.Preferences) : null,
            PerformanceHistory = request.PerformanceHistory != null ? JsonSerializer.Serialize(request.PerformanceHistory) : null,
            ForceLanguage = request.ForceLanguage
        };

        var saved = await _repository.CreateOrUpdateContextAsync(context);
        _logger.LogInformation("Context synced for user {UserId}", userId);

        return MapToChatbotContextResponse(saved);
    }

    #region Private Helper Methods

    private async Task<FastApiChatRequest> BuildFastApiRequestAsync(int userId, List<Message> messages, bool includeContext)
    {
        var request = new FastApiChatRequest
        {
            Messages = messages.Select(m => new FastApiMessage
            {
                Role = m.Role,
                Content = m.Content,
                Attachments = DeserializeJsonList<AttachmentDto>(m.Attachments)
            }).ToList(),
            MaxTokens = _platformSettings?.GetInt(PlatformSettingDefinitions.WinAiChatMaxTokens)
                ?? _configuration.GetValue<int>("Chatbot:MaxTokens", 2000),
            Temperature = _platformSettings != null
                ? (float)_platformSettings.GetDecimal(PlatformSettingDefinitions.WinAiChatTemperature)
                : _configuration.GetValue<float>("Chatbot:Temperature", 0.7f)
        };

        if (includeContext)
        {
            var context = await _repository.GetContextForUserAsync(userId);
            request.UserContext = context != null
                ? MapToChatbotContextResponse(context)
                : new ChatbotContextResponse { Id = 0, UserId = userId };
            // SystemPrompt délibérément null : FastAPI/prompt_builder.py construit le prompt
            // différencié par rôle avec VARK, lacunes, mémoires, performances, etc.

            // EnrolledSubjects/Grade toujours recalculés en direct (donnée
            // réelle et à jour), plutôt que la valeur potentiellement absente/
            // périmée du ChatbotContext synchronisé  voir
            // GetLiveProfileContextAsync. Nécessaire pour que RAG (côté
            // Python) sache quelles formations l'utilisateur a le droit de
            // voir citées (voir RAG/README.md, "Intégration au chat WinAI"),
            // et pour que le prompt système connaisse le vrai niveau scolaire.
            var liveProfile = await GetLiveProfileContextAsync(userId);
            request.UserContext.Grade = liveProfile.Grade;
            request.UserContext.EnrolledSubjects = liveProfile.EnrolledSubjects;
            request.UserContext.EnrolledCourses = liveProfile.EnrolledCourses;

            // Module 13 (lot 6) : bug mobile confirmé par l'audit  ce même
            // objet UserContext ne portait ni le rôle ni les identifiants des
            // enfants, si bien que le conseiller mobile ignorait
            // systématiquement quels enfants sont liés au parent (le web
            // transmet ces champs lui-même depuis ParentWinAITab.tsx, mais le
            // mobile appelle ce même service .NET sans jamais les connaître).
            // Toujours recalculés en direct comme Grade/EnrolledSubjects
            // ci-dessus : le rôle peut changer, et le lien parent-enfant doit
            // rester vérifié côté serveur, jamais transmis tel quel par le client.
            var role = await _db.Users.Where(u => u.Id == userId).Select(u => u.Role).FirstOrDefaultAsync();
            request.UserContext.Role = role;
            if (role == "parent")
            {
                request.UserContext.ChildIds = await _db.ParentStudentLinks
                    .Where(l => l.ParentId == userId && l.Status == "accepted")
                    .Select(l => l.StudentId)
                    .ToListAsync();
            }
        }

        return request;
    }

    /// <summary>
    /// FastAPI/Pydantic (schemas.py::ChatRequest, ChatResponse) attend du
    /// snake_case strict, sans alias ni insensibilité à la casse. Les
    /// méthodes PostAsJsonAsync/ReadFromJsonAsync par défaut sérialisent en
    /// camelCase (JsonSerializerDefaults.Web)  vérifié empiriquement
    /// (json Content.Create sur ces mêmes DTO produit "userContext",
    /// "enrolledSubjects", etc.), pas en PascalCase comme on pourrait le
    /// supposer de JsonSerializerOptions.Default. Sans cette policy,
    /// `UserContext` (donc tout le contexte WinAI : formations inscrites,
    /// page consultée, lacunes...) atterrissait sous la clé "userContext",
    /// que `ChatRequest.user_context` (Pydantic) ignore silencieusement
    /// (le champ a une valeur par défaut, donc pas d'erreur 422  juste une
    /// perte de contexte totale et silencieuse). Idem en sens inverse pour
    /// `tokens_used`/`generation_time_ms` à la désérialisation de la
    /// réponse. SnakeCaseLower (net8.0+) corrige les deux sens.
    /// </summary>
    private static readonly JsonSerializerOptions _fastApiJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

/// <summary>Champs refusés par FastAPI (422) : emplacement et message seulement, jamais le contenu saisi.</summary>
    private static async Task<string> DescribeFastApiErrorAsync(HttpResponseMessage response)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == System.Text.Json.JsonValueKind.Array)
                return string.Join("; ", detail.EnumerateArray().Select(e =>
                    (e.TryGetProperty("loc", out var loc) ? string.Join(".", loc.EnumerateArray().Select(x => x.ToString())) : "?") + " : " +
                    (e.TryGetProperty("msg", out var msg) ? msg.GetString() : "?")));
            return doc.RootElement.TryGetProperty("detail", out var d) ? d.ToString() : "";
        }
        catch { return ""; }
    }

    private async Task<FastApiChatResponse> CallFastApiServiceAsync(FastApiChatRequest request)
    {
        try
        {
            // ChatRequest (schemas.py) borne max_tokens entre 100 et 4000 : au-delà, 422 et aucune réponse.
            request.MaxTokens = Math.Clamp(request.MaxTokens, 100, 4000);
            var client = _httpClientFactory.CreateClient("FastApiClient");
            // Le service IA exige le jeton de l'utilisateur (comme le flux SSE, qui le relaie) :
            // sans lui, ce repli REST recevait 403 et l'élève lisait « je ne peux pas répondre ».
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "/api/chatbot/chat")
            {
                Content = JsonContent.Create(request, options: _fastApiJsonOptions)
            };
            var incoming = _httpContextAccessor?.HttpContext?.Request.Headers["Authorization"].ToString();
            if (!string.IsNullOrEmpty(incoming))
                httpRequest.Headers.TryAddWithoutValidation("Authorization", incoming);
            var response = await client.SendAsync(httpRequest);

            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<FastApiChatResponse>(_fastApiJsonOptions);
                return result ?? new FastApiChatResponse
                {
                    Success = false,
                    Error = "Empty response from AI service"
                };
            }

            _logger.LogError("FastApi service returned {StatusCode} {Detail}", response.StatusCode, await DescribeFastApiErrorAsync(response));
            return new FastApiChatResponse
            {
                Success = false,
                Error = $"AI service returned {response.StatusCode}",
                Content = "Désolé, je ne peux pas répondre pour le moment. Veuillez réessayer."
            };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Failed to reach FastApi service");
            return new FastApiChatResponse
            {
                Success = false,
                Error = ex.Message,
                Content = "Le service IA n'est pas disponible actuellement. Veuillez réessayer plus tard."
            };
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "FastApi service request timeout");
            return new FastApiChatResponse
            {
                Success = false,
                Error = "Request timeout",
                Content = "La requête a pris trop de temps. Veuillez réessayer avec un message plus court."
            };
        }
    }

    private string GenerateConversationTitle(string firstMessage)
    {
        // Générer un titre basé sur les premiers mots du message
        var words = firstMessage.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var title = string.Join(" ", words.Take(6));
        
        if (words.Length > 6)
        {
            title += "...";
        }

        return title.Length > 100 ? title[..100] : title;
    }

    private static MessageResponse MapToMessageResponse(Message message)
    {
        return new MessageResponse
        {
            Id = message.Id,
            ConversationId = message.ConversationId,
            Role = message.Role,
            Content = message.Content,
            Attachments = DeserializeJsonList<AttachmentDto>(message.Attachments),
            TokensUsed = message.TokensUsed,
            FeedbackRating = message.FeedbackRating,
            FeedbackComment = message.FeedbackComment,
            GenerationTimeMs = message.GenerationTimeMs,
            CreatedAt = message.CreatedAt
        };
    }

    private static ConversationResponse MapToConversationResponse(Conversation conversation)
    {
        return new ConversationResponse
        {
            Id = conversation.Id,
            Title = conversation.Title,
            Tags = DeserializeJsonList<string>(conversation.Tags),
            IsActive = conversation.IsActive,
            LastMessageAt = conversation.LastMessageAt,
            MessageCount = conversation.MessageCount,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt
        };
    }

    private static ChatbotContextResponse MapToChatbotContextResponse(ChatbotContext context)
    {
        return new ChatbotContextResponse
        {
            Id = context.Id,
            UserId = context.UserId,
            EducationLevel = context.EducationLevel,
            Grade = context.Grade,
            Objectives = DeserializeJsonList<string>(context.UserObjectives),
            EnrolledSubjects = DeserializeJsonList<EnrolledSubjectDto>(context.EnrolledSubjects),
            RecentActivity = DeserializeJsonList<RecentActivityDto>(context.RecentActivity),
            NavigationHistory = DeserializeJsonList<NavigationItemDto>(context.NavigationHistory),
            Preferences = DeserializeJsonDict(context.Preferences),
            LearningStyle = context.LearningStyle,
            PerformanceHistory = DeserializeJsonDict<string, float>(context.PerformanceHistory),
            ForceLanguage = context.ForceLanguage,
            CreatedAt = context.CreatedAt,
            UpdatedAt = context.UpdatedAt
        };
    }

    private static List<T>? DeserializeJsonList<T>(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<T>>(json);
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, object>? DeserializeJsonDict(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<Dictionary<string, object>>(json); }
        catch { return null; }
    }

    private static Dictionary<TKey, TValue>? DeserializeJsonDict<TKey, TValue>(string? json)
        where TKey : notnull
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<Dictionary<TKey, TValue>>(json); }
        catch { return null; }
    }

    #endregion
}
