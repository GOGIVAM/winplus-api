using System.ComponentModel.DataAnnotations;

namespace Backend.Models.DTOs;

#region Request DTOs

/// <summary>
/// DTO pour envoyer un message au chatbot
/// </summary>
public class SendMessageRequest
{
    /// <summary>
    /// ID de la conversation existante (optionnel pour nouvelle conv.)
    /// </summary>
    public int? ConversationId { get; set; }

    /// <summary>
    /// Contenu du message utilisateur
    /// </summary>
    [Required]
    [MinLength(1)]
    [MaxLength(10000)]
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Pièces jointes (images en base64, URLs)
    /// </summary>
    public List<AttachmentDto>? Attachments { get; set; }

    /// <summary>
    /// Inclure le contexte utilisateur dans la requête
    /// </summary>
    public bool IncludeContext { get; set; } = true;

    /// <summary>
    /// Identifiant du message utilisateur généré côté client (UUID), identique
    /// sur le flux SSE, le repli REST et « Réessayer » pour un même message
    /// (Partie 8.7) : le serveur ne le décompte qu'une fois. Optionnel pour
    /// les clients hérités (le mobile ne l'envoie pas encore).
    /// </summary>
    [MaxLength(64)]
    public string? ClientMessageId { get; set; }

    /// <summary>
    /// Lot 9.7b (18.21) : mode « base de connaissance » activé par
    /// l'utilisateur dans le chat (désactivé par défaut). Sans lui, la base de
    /// connaissance (RAG) n'est pas interrogée ; avec lui, le coût réel de la
    /// recherche est ajouté au décompte du message.
    /// </summary>
    public bool KnowledgeBase { get; set; }

    /// <summary>
    /// Résumé, préparé par le site, de ce que l'élève étudie dans « Mon
    /// programme » (classe, matières, chapitres en cours). Joint aux objectifs
    /// transmis à WinAI pour coller au programme officiel. Optionnel.
    /// </summary>
    [MaxLength(1500)]
    public string? ProgrammeContext { get; set; }

    /// <summary>
    /// Atelier WinAI : sources choisies pour ce message ({type, id} : document, epreuve, formation,
    /// erreurs-quiz). L'accès à chacune est contrôlé côté serveur ; 10 au plus.
    /// </summary>
    public List<SourceRefDto>? Sources { get; set; }

    /// <summary>Filtre RAG des sources, posé par le contrôleur après contrôle d'accès. Jamais lu du client.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public object? ResolvedSourcesFilter { get; set; }

    /// <summary>Contexte texte des sources (ex. erreurs de quiz), posé par le contrôleur. Jamais lu du client.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ResolvedSourcesContext { get; set; }

    /// <summary>Tuteurs recommandés pour ce message (user_context.tutor_request), posés par le contrôleur. Jamais lus du client.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public object? ResolvedTutorRequest { get; set; }

    /// <summary>Cartes de ces tuteurs, enregistrées avec le message de WinAI. Jamais lues du client.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<AttachmentDto>? ResolvedTutorAttachments { get; set; }
}

/// <summary>
/// DTO pour une pièce jointe
/// </summary>
public class AttachmentDto
{
    /// <summary>
    /// Type: "image", "file", "equation"
    /// </summary>
    [Required]
    [MaxLength(20)]
    public string Type { get; set; } = "image";

    /// <summary>
    /// URL ou contenu base64
    /// </summary>
    [Required]
    public string Data { get; set; } = string.Empty;

    /// <summary>
    /// Nom du fichier (optionnel)
    /// </summary>
    [MaxLength(255)]
    public string? FileName { get; set; }

    /// <summary>
    /// Type MIME
    /// </summary>
    [MaxLength(100)]
    public string? MimeType { get; set; }
}

public class StreamAttachment
{
    public string Type { get; set; } = "image"; // "image" | "document"
    /// <summary>Data URL (data:image/jpeg;base64,...) or raw base64</summary>
    public string Data { get; set; } = string.Empty;
    public string? MimeType { get; set; }
    public string? FileName { get; set; }
}

/// <summary>
/// DTO pour le streaming SSE du chatbot
/// </summary>
public class StreamChatRequest
{
    // [Required] + [MinLength(1)] renvoyaient un 400 AVANT l'entree dans
    // l'action : envoyer une image sans legende etait donc impossible, quelle
    // que soit la logique du controleur. La verification « message vide ET
    // aucune piece jointe » se fait maintenant dans StreamChat.
    [MaxLength(10000)]
    public string Message { get; set; } = string.Empty;

    public int? ConversationId { get; set; }

    [MaxLength(20)]
    public string? Model { get; set; }

    /// <summary>Préférence langue explicite : "french" | "english"</summary>
    [MaxLength(10)]
    public string? ForceLanguage { get; set; }

    public List<StreamAttachment>? Attachments { get; set; }

    /// <summary>Voir <see cref="SendMessageRequest.ClientMessageId"/> (Partie 8.7).</summary>
    [MaxLength(64)]
    public string? ClientMessageId { get; set; }

    /// <summary>
    /// Lot 9.7b (18.21) : mode « base de connaissance » activé par
    /// l'utilisateur dans le chat (désactivé par défaut). Sans lui, la base de
    /// connaissance (RAG) n'est pas interrogée ; avec lui, le coût réel de la
    /// recherche est ajouté au décompte du message.
    /// </summary>
    public bool KnowledgeBase { get; set; }

    /// <summary>
    /// Résumé, préparé par le site, de ce que l'élève étudie dans « Mon
    /// programme » (classe, matières, chapitres en cours). Joint aux objectifs
    /// transmis à WinAI pour coller au programme officiel. Optionnel.
    /// </summary>
    [MaxLength(1500)]
    public string? ProgrammeContext { get; set; }

    /// <summary>
    /// Atelier WinAI : sources choisies pour ce message ({type, id} : document, epreuve, formation,
    /// erreurs-quiz). L'accès à chacune est contrôlé côté serveur ; 10 au plus.
    /// </summary>
    public List<SourceRefDto>? Sources { get; set; }
}

/// <summary>
/// DTO pour créer une conversation
/// </summary>
public class CreateConversationRequest
{
    /// <summary>
    /// Titre de la conversation
    /// </summary>
    [MaxLength(255)]
    public string Title { get; set; } = "Nouvelle conversation";

    /// <summary>
    /// Tags pour catégoriser
    /// </summary>
    public List<string>? Tags { get; set; }

    /// <summary>
    /// Métadonnées additionnelles
    /// </summary>
    public Dictionary<string, object>? Metadata { get; set; }
}

/// <summary>
/// DTO pour mettre à jour une conversation
/// </summary>
public class UpdateConversationRequest
{
    /// <summary>
    /// Nouveau titre
    /// </summary>
    [MaxLength(255)]
    public string? Title { get; set; }

    /// <summary>
    /// Nouveaux tags
    /// </summary>
    public List<string>? Tags { get; set; }

    /// <summary>
    /// Activer/désactiver la conversation
    /// </summary>
    public bool? IsActive { get; set; }
}

/// <summary>
/// DTO pour le feedback sur un message
/// </summary>
public class MessageFeedbackRequest
{
    /// <summary>
    /// Note: -1 (négatif), 0 (neutre), 1 (positif)
    /// </summary>
    [Range(-1, 1)]
    public int Rating { get; set; }

    /// <summary>
    /// Commentaire optionnel
    /// </summary>
    [MaxLength(1000)]
    public string? Comment { get; set; }
}

/// <summary>
/// DTO pour synchroniser le contexte utilisateur
/// </summary>
public class SyncContextRequest
{
    /// <summary>
    /// Niveau d'études
    /// </summary>
    [MaxLength(50)]
    public string? EducationLevel { get; set; }

    /// <summary>
    /// Classe/Année
    /// </summary>
    [MaxLength(50)]
    public string? Grade { get; set; }

    /// <summary>
    /// Objectifs d'apprentissage
    /// </summary>
    public List<string>? Objectives { get; set; }

    /// <summary>
    /// Matières inscrites avec progression
    /// </summary>
    public List<EnrolledSubjectDto>? EnrolledSubjects { get; set; }

    /// <summary>
    /// Activités récentes
    /// </summary>
    public List<RecentActivityDto>? RecentActivity { get; set; }

    /// <summary>
    /// Historique de navigation
    /// </summary>
    public List<NavigationItemDto>? NavigationHistory { get; set; }

    /// <summary>
    /// Préférences utilisateur
    /// </summary>
    public Dictionary<string, object>? Preferences { get; set; }

    /// <summary>
    /// Scores moyens par matière sur les 30 derniers jours : {"Mathématiques": 14.5, "Physique": 11.0}
    /// </summary>
    public Dictionary<string, float>? PerformanceHistory { get; set; }

    /// <summary>
    /// Langue forcée : "french" | "english" | "pidgin"
    /// </summary>
    [MaxLength(10)]
    public string? ForceLanguage { get; set; }
}

/// <summary>
/// DTO pour une matière inscrite
/// </summary>
public class EnrolledSubjectDto
{
    public int SubjectId { get; set; }
    public string Title { get; set; } = string.Empty;
    public decimal Progress { get; set; }
    public DateTime? LastAccessedAt { get; set; }
}

/// <summary>
/// Équivalent de EnrolledSubjectDto pour les formations enseignant (entité
/// Course/CourseEnrollment, distincte de Subject)  nécessaire pour que
/// RAG (côté Python) puisse filtrer l'accès aux citations dont le chunk ne
/// porte qu'un course_id (leçons de TeacherCourseController).
/// </summary>
public class EnrolledCourseDto
{
    public int CourseId { get; set; }
    public string Title { get; set; } = string.Empty;
    public decimal Progress { get; set; }
    public DateTime? LastAccessedAt { get; set; }
}

/// <summary>
/// DTO pour une activité récente
/// </summary>
public class RecentActivityDto
{
    public string Type { get; set; } = string.Empty;
    public int? SubjectId { get; set; }
    public string? SubjectTitle { get; set; }
    public int? ContentId { get; set; }
    public decimal? Score { get; set; }
    public DateTime At { get; set; }
}

/// <summary>
/// DTO pour un élément de navigation
/// </summary>
public class NavigationItemDto
{
    public string Path { get; set; } = string.Empty;
    public string? Title { get; set; }
    public DateTime At { get; set; }
}

#endregion

#region Response DTOs

/// <summary>
/// DTO de réponse pour un message
/// </summary>
public class MessageResponse
{
    public int Id { get; set; }
    public int ConversationId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public List<AttachmentDto>? Attachments { get; set; }
    public int? TokensUsed { get; set; }
    public int? FeedbackRating { get; set; }
    public string? FeedbackComment { get; set; }
    public int? GenerationTimeMs { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// DTO de réponse après envoi d'un message
/// </summary>
public class ChatResponse
{
    /// <summary>
    /// ID de la conversation
    /// </summary>
    public int ConversationId { get; set; }

    /// <summary>
    /// Message utilisateur
    /// </summary>
    public MessageResponse UserMessage { get; set; } = null!;

    /// <summary>
    /// Réponse de l'assistant
    /// </summary>
    public MessageResponse AssistantMessage { get; set; } = null!;

    /// <summary>
    /// Tokens totaux utilisés
    /// </summary>
    public int TotalTokensUsed { get; set; }

    /// <summary>
    /// Faux quand FastAPI/DeepSeek a échoué et que le contenu assistant n'est
    /// qu'un message de repli (« service indisponible »). Interne : sert au
    /// contrôleur à libérer la réserve de quota au lieu de facturer une
    /// réponse qui n'a pas eu lieu (point D, passe 8.10). Jamais sérialisé.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AiServiceSucceeded { get; set; } = true;
    /// <summary>Atelier WinAI : sources réellement citées ({type, id, title, page}), si des sources ont été choisies.</summary>
    public List<object>? Sources { get; set; }

    /// <summary>Citations brutes du service WinAI, traduites par le contrôleur dans <see cref="Sources"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Text.Json.JsonElement? RawCitations { get; set; }
}

/// <summary>
/// DTO de réponse pour une conversation
/// </summary>
public class ConversationResponse
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public List<string>? Tags { get; set; }
    public bool IsActive { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public int MessageCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Aperçu du dernier message
    /// </summary>
    public string? LastMessagePreview { get; set; }
}

/// <summary>
/// DTO de réponse détaillée pour une conversation avec messages
/// </summary>
public class ConversationDetailResponse : ConversationResponse
{
    public List<MessageResponse> Messages { get; set; } = new();
}

/// <summary>
/// DTO de réponse paginée pour les conversations
/// </summary>
public class PaginatedConversationsResponse
{
    public List<ConversationResponse> Conversations { get; set; } = new();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages { get; set; }
    public bool HasNextPage { get; set; }
    public bool HasPreviousPage { get; set; }
}

/// <summary>
/// DTO de réponse pour le contexte utilisateur
/// </summary>
public class ChatbotContextResponse
{
    public int Id { get; set; }
    public int UserId { get; set; }

    /// <summary>
    /// Module 13 (lot 6) : rôle de l'utilisateur, absent jusqu'ici de cet
    /// objet envoyé à FastAPI (ChatRequest.user_context.role, Python). Sans
    /// ce champ, le conseiller mobile ne pouvait jamais savoir qu'il
    /// s'adressait à un parent  tombait systématiquement sur le prompt
    /// élève côté Python (role par défaut "student").
    /// </summary>
    public string? Role { get; set; }

    /// <summary>
    /// Module 13 (lot 6) : identifiants des enfants liés, absents jusqu'ici
    /// (ChatRequest.user_context.child_ids, Python). Sans ce champ, le
    /// conseiller mobile ignorait systématiquement quels enfants sont liés
    /// au parent, contrairement au web (ParentWinAITab.tsx les transmet).
    /// </summary>
    public List<int>? ChildIds { get; set; }

    public string? EducationLevel { get; set; }
    public string? Grade { get; set; }
    public List<string>? Objectives { get; set; }
    public List<EnrolledSubjectDto>? EnrolledSubjects { get; set; }
    public List<EnrolledCourseDto>? EnrolledCourses { get; set; }
    public List<RecentActivityDto>? RecentActivity { get; set; }
    public List<NavigationItemDto>? NavigationHistory { get; set; }
    public Dictionary<string, object>? Preferences { get; set; }
    public string? LearningStyle { get; set; }
    public Dictionary<string, float>? PerformanceHistory { get; set; }
    public string? ForceLanguage { get; set; }

    /// <summary>
    /// Tuteurs choisis par la plateforme pour ce message (user_context.tutor_request, Python), sur le chemin REST
    /// (01/12/2026). Seulement dans la requête envoyée à FastAPI, jamais rempli dans GET /chatbot/context.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public object? TutorRequest { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

#endregion

#region Internal DTOs (Communication FastApi)

/// <summary>
/// DTO pour la requête vers FastApi/DeepSeek
/// </summary>
public class FastApiChatRequest
{
    public List<FastApiMessage> Messages { get; set; } = new();
    public string? SystemPrompt { get; set; }
    public ChatbotContextResponse? UserContext { get; set; }
    public int MaxTokens { get; set; } = 2000;
    public float Temperature { get; set; } = 0.7f;
    public Dictionary<string, float>? PerformanceHistory { get; set; }
    public string? ForceLanguage { get; set; }
    /// <summary>
    /// Réserve de quota .NET du message (sérialisée « client_message_id »),
    /// exigée par FastAPI /chat depuis la décision 10.4.
    /// </summary>
    public string? ClientMessageId { get; set; }

    /// <summary>Lot 9.7b : mode « base de connaissance » (sérialisé « knowledge_base »).</summary>
    public bool KnowledgeBase { get; set; }

    /// <summary>Atelier WinAI : filtre des sources choisies (sérialisé « sources_filter »).</summary>
    public object? SourcesFilter { get; set; }

    /// <summary>Atelier WinAI : contexte texte des sources (sérialisé « sources_context »).</summary>
    public string? SourcesContext { get; set; }
}

/// <summary>
/// DTO pour un message dans la requête FastApi
/// </summary>
public class FastApiMessage
{
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public List<AttachmentDto>? Attachments { get; set; }
}

/// <summary>
/// DTO pour la réponse de FastApi/DeepSeek
/// </summary>
public class FastApiChatResponse
{
    public string Content { get; set; } = string.Empty;
    public int TokensUsed { get; set; }
    public int GenerationTimeMs { get; set; }
    public string? Model { get; set; }
    public bool Success { get; set; } = true;
    public string? Error { get; set; }
    /// <summary>Atelier WinAI : citations des sources choisies ({doc_id, subject_id, course_id, title, page}).</summary>
    public System.Text.Json.JsonElement? Citations { get; set; }
}

/// <summary>Atelier WinAI : une source choisie pour un message (type : document, epreuve, formation, erreurs-quiz).</summary>
public class SourceRefDto
{
    [Required, MaxLength(20)]
    public string Type { get; set; } = string.Empty;
    public int Id { get; set; }
}

#endregion
