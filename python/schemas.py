#!/usr/bin/env python3
"""
Schémas Pydantic pour validation des requêtes/réponses FastAPI
"""

from pydantic import BaseModel, Field, EmailStr, AliasChoices
from typing import Optional, List, Dict, Any
from datetime import datetime
from enum import Enum


# ==================== ENUMS ====================
class UserRole(str, Enum):
    student = "student"
    teacher = "teacher"
    parent = "parent"
    admin = "admin"
    # Rôle officiel des comptes établissement (§7.5 du suivi). "organization"
    # est conservé le temps de la migration des comptes historiques en base :
    # les deux valeurs ont coexisté, et le rejeter ferait échouer la validation
    # d'un jeton encore porteur de l'ancienne valeur.
    institution = "institution"
    organization = "organization"


class LearningStyle(str, Enum):
    visual = "visual"
    auditory = "auditory"
    reading_writing = "reading_writing"
    kinesthetic = "kinesthetic"


# ==================== SUBJECT & CONTENT SCHEMAS ====================
class CourseContentBase(BaseModel):
    title: str = Field(..., min_length=1, max_length=255)
    description: Optional[str] = Field(None, max_length=2000)
    video_url: Optional[str] = None
    document_url: Optional[str] = None
    order_index: int = Field(default=0, ge=0)
    duration_minutes: int = Field(default=0, ge=0)
    is_locked: bool = Field(default=True)


class CourseContentResponse(CourseContentBase):
    id: int
    subject_id: int
    created_at: datetime
    updated_at: Optional[datetime] = None

    class Config:
        from_attributes = True


class SubjectBase(BaseModel):
    title: str = Field(..., min_length=1, max_length=255)
    description: Optional[str] = Field(None, max_length=2000)
    category: Optional[str] = Field(None, max_length=100)
    thumbnail_url: Optional[str] = None
    price: float = Field(default=0, ge=0)
    is_published: bool = Field(default=False)
    is_featured: bool = Field(default=False)


class SubjectCreate(SubjectBase):
    pass


class SubjectUpdate(BaseModel):
    title: Optional[str] = Field(None, min_length=1, max_length=255)
    description: Optional[str] = Field(None, max_length=2000)
    category: Optional[str] = Field(None, max_length=100)
    thumbnail_url: Optional[str] = None
    price: Optional[float] = Field(None, ge=0)
    is_published: Optional[bool] = None
    is_featured: Optional[bool] = None


class SubjectResponse(SubjectBase):
    id: int
    enrollment_count: int
    average_rating: float
    total_ratings: int
    created_at: datetime
    updated_at: Optional[datetime] = None
    is_deleted: bool
    contents: Optional[List[CourseContentResponse]] = []

    class Config:
        from_attributes = True


# ==================== USER & ENROLLMENT SCHEMAS ====================
class UserBase(BaseModel):
    email: EmailStr
    first_name: Optional[str] = Field(None, max_length=100)
    last_name: Optional[str] = Field(None, max_length=100)
    role: UserRole = UserRole.student


class UserCreate(UserBase):
    password: str = Field(..., min_length=8)


class UserResponse(UserBase):
    id: int
    created_at: datetime

    class Config:
        from_attributes = True


class UserProfileResponse(UserResponse):
    education_level: Optional[str] = None
    grade: Optional[str] = None
    learning_style: Optional[LearningStyle] = None
    objectives: Optional[List[str]] = []
    enrolled_subjects: Optional[List[SubjectResponse]] = []


class EnrollmentBase(BaseModel):
    user_id: int
    subject_id: int
    progress_percentage: float = Field(default=0, ge=0, le=100)
    is_completed: bool = Field(default=False)


class EnrollmentResponse(EnrollmentBase):
    id: int
    enrolled_at: datetime
    completed_at: Optional[datetime] = None

    class Config:
        from_attributes = True


# ==================== ANALYSIS & NLP SCHEMAS ====================
class AnalysisRequest(BaseModel):
    text: str = Field(..., min_length=1)
    metadata: Optional[Dict[str, Any]] = None


class AnalysisResponse(BaseModel):
    text: str
    difficulty_level: str  # facile, moyen, difficile
    complexity_score: float
    estimated_duration_minutes: int
    key_concepts: List[str]
    vocabulary_complexity: Dict[str, Any]


class RecommendationRequest(BaseModel):
    user_id: int
    limit: int = Field(default=5, ge=1, le=20)


class RecommendationResponse(BaseModel):
    id: int
    title: str
    description: Optional[str]
    category: str
    price: float
    average_rating: float
    enrollment_count: int
    similarity_score: Optional[float] = None


class RecommendationsListResponse(BaseModel):
    success: bool
    count: int
    recommendations: List[RecommendationResponse]
    data_source: str = "content_based"


# ==================== PROGRESS ANALYSIS SCHEMAS ====================
class ProgressStatsResponse(BaseModel):
    total_enrolled_subjects: int
    completed_subjects: int
    completion_rate: float
    enrolled_days: int
    total_learning_time_hours: float
    average_session_duration_minutes: float
    avg_score: Optional[float] = None
    trend: Optional[str] = None


class ProgressAnalysisResponse(BaseModel):
    success: bool
    user_id: int
    overview: ProgressStatsResponse
    analysis: Dict[str, Any]
    recommendations: List[str]
    estimated_completion_date: Optional[str] = None
    history: Optional[List[Dict[str, Any]]] = []
    strong_areas: Optional[List[str]] = []
    weak_areas: Optional[List[str]] = []


# ==================== CHATBOT SCHEMAS ====================
class AttachmentBase(BaseModel):
    type: str  # "image", "equation", "file", etc.
    data: Optional[str] = None
    file_name: Optional[str] = None


class ChatMessage(BaseModel):
    role: str = Field(..., pattern="^(user|assistant|system)$")
    content: str = Field(..., min_length=1)
    attachments: Optional[List[AttachmentBase]] = []


class EnrolledSubjectRef(BaseModel):
    """Référence légère à une formation inscrite, telle qu'envoyée par
    ASP.NET Core (ChatbotService.BuildFastApiRequestAsync ->
    EnrolledSubjectDto, sérialisé en snake_case explicite via
    JsonNamingPolicy.SnakeCaseLower côté .NET, vérifié empiriquement).
    Volontairement minimal (id + titre) plutôt que le SubjectResponse
    complet (qui exige des champs jamais fournis par .NET ici comme
    enrollment_count/average_rating et aurait fait échouer la validation
    Pydantic dès qu'une vraie liste non vide était envoyée). AliasChoices
    garde une tolérance PascalCase en filet de sécurité si un futur
    appelant .NET oublie d'appliquer cette policy."""

    id: int = Field(validation_alias=AliasChoices("id", "SubjectId", "subject_id"))
    title: str = Field(validation_alias=AliasChoices("title", "Title"))

    class Config:
        populate_by_name = True


class EnrolledCourseRef(BaseModel):
    """Équivalent de EnrolledSubjectRef pour les formations créées par des
    enseignants (entité Course/CourseEnrollment côté .NET, distincte de
    Subject)  nécessaire pour que le filtrage d'accès aux citations
    (topo, point 5) fonctionne aussi pour les chunks indexés avec
    seulement `course_id` (leçons de TeacherCourseController), pas
    seulement `subject_id`."""

    id: int = Field(validation_alias=AliasChoices("id", "CourseId", "course_id"))
    title: str = Field(validation_alias=AliasChoices("title", "Title"))

    class Config:
        populate_by_name = True


class ChatbotContextRequest(BaseModel):
    role: Optional[str] = "student"                             # student | teacher | parent | admin | organization
    first_name: Optional[str] = None
    education_level: Optional[str] = None
    grade: Optional[str] = None
    enrolled_subjects: Optional[List[EnrolledSubjectRef]] = []
    enrolled_courses: Optional[List[EnrolledCourseRef]] = []    # Formations enseignant (Course), distinctes de Subject
    objectives: Optional[List[str]] = []
    learning_style: Optional[str] = None
    performance_history: Optional[Dict[str, float]] = {}       # {"Maths": 14.5, "Physique": 11.0}
    child_ids: Optional[List[int]] = []                        # For parents: IDs of children to inject context
    force_language: Optional[str] = None                       # "french" | "english" | "pidgin"
    recent_activity: Optional[List[Dict[str, Any]]] = []       # [{"type": "quiz", "subjectTitle": "Maths", "score": 58}]
    navigation_history: Optional[List[Dict[str, Any]]] = []    # [{"path": "/subjects/1", "title": "Trigonométrie"}]
    # Recommandation de répétiteurs (30/11/2026) : critères et répétiteurs choisis par l'API .NET (recherche publique).
    # WinAI ne présente que cette liste ; None quand le message ne demande pas de répétiteur.
    tutor_request: Optional[Dict[str, Any]] = None


class ChatRequest(BaseModel):
    messages: List[ChatMessage]
    system_prompt: Optional[str] = None
    user_context: Optional[ChatbotContextRequest] = None
    max_tokens: int = Field(default=2000, ge=100, le=4000)
    temperature: float = Field(default=0.7, ge=0, le=1.0)
    # Décision 10.4 : identifiant de la réserve de quota posée par .NET pour
    # ce message (même rôle que StreamChatBody.client_message_id sur /stream).
    # Sans réserve valide, /chat refuse le message (services/ai_quota.py).
    client_message_id: Optional[str] = None
    # Lot 9.7b (18.21) : mode « base de connaissance » activé par l'utilisateur (désactivé par défaut).
    knowledge_base: bool = False
    # Atelier WinAI : sources choisies par l'utilisateur, déjà contrôlées et traduites
    # par le .NET ({doc_ids, subject_ids, course_ids}), et contexte texte associé
    # (ex. ses erreurs de quiz). La recherche se limite alors à ces sources.
    sources_filter: Optional[Dict[str, List[Any]]] = None
    sources_context: Optional[str] = Field(default=None, max_length=6000)


class ChatResponse(BaseModel):
    content: str
    tokens_used: int
    generation_time_ms: int
    success: bool
    error: Optional[str] = None
    # Déclarés ici sinon FastAPI les retire de la réponse (response_model) : coût de la recherche RAG,
    # et citations des sources choisies (atelier WinAI), relayées par le .NET au client.
    rag_tokens: int = 0
    citations: List[Dict[str, Any]] = Field(default_factory=list)


# ==================== HEALTH CHECK SCHEMAS ====================
class HealthResponse(BaseModel):
    status: str
    service: str
    version: str
    database: str


class ChatbotHealthResponse(BaseModel):
    status: str
    service: str
    ai_service: Dict[str, Any]


# ==================== API RESPONSE SCHEMAS ====================
class ApiResponse(BaseModel):
    success: bool
    message: Optional[str] = None
    data: Optional[Dict[str, Any]] = None
    error: Optional[str] = None


class PaginatedResponse(BaseModel):
    success: bool
    count: int
    data: List[Dict[str, Any]]


# ==================== LEARNING PATH SCHEMAS ====================
class LearningPathPhase(BaseModel):
    phase: int
    name: str
    duration_days: int
    focus_areas: List[str]
    difficulty: str
    target_completion: float
    actions: List[str]


class LearningPathRecommendations(BaseModel):
    daily_study_time: str
    focus_areas: List[str]
    growth_areas: List[str]


class LearningPathResponse(BaseModel):
    success: bool
    user_id: int
    learning_velocity: float
    total_duration_days: int
    estimated_end_date: str
    phases: List[LearningPathPhase]
    recommendations: LearningPathRecommendations
    generated_at: str


# ==================== ADAPTIVE QUIZ SCHEMAS ====================
class AdaptiveQuizRequest(BaseModel):
    user_id: int
    subject: str = ""
    count: int = Field(default=8, ge=3, le=20)

    # Profil transmis par le front (tous optionnels : anciens clients compatibles)
    education_level: Optional[str] = None
    grade: Optional[str] = None
    #  Moyenne des tentatives récentes, sur 100
    recent_score: Optional[int] = Field(default=None, ge=0, le=100)
    attempts_count: int = 0
    weak_topics: List[str] = Field(default_factory=list)
    strong_topics: List[str] = Field(default_factory=list)
    #  remediation | consolidation | stretch
    mode: str = "consolidation"
    # Lot 10.6 : langue des questions ("fr" | "en"). Absent : en-tête
    # X-User-Locale, sinon français.
    language: Optional[str] = None


class AdaptiveQuizQuestion(BaseModel):
    id: int
    question: str
    options: List[str]
    correct_answer: str
    explanation: str
    difficulty: str
    topic: str


class AdaptiveQuizResponse(BaseModel):
    success: bool
    subject: str
    #  Palier réellement appliqué : remediation | consolidation | stretch
    mode: str = "consolidation"
    weak_areas: List[str]
    questions: List[AdaptiveQuizQuestion]
    count: int
    generated_at: str


# ==================== LEARNING STYLE SCHEMAS ====================
class LearningStyleAnswer(BaseModel):
    question_id: str
    style_tag: str  # "V", "A", "R", "K"


class LearningStyleRequest(BaseModel):
    answers: List[LearningStyleAnswer]


class LearningStyleResponse(BaseModel):
    success: bool
    style: str  # visual | auditory | reading_writing | kinesthetic | mixed
    label: str
    description: str
    winplus_tips: List[str]
    score_breakdown: Dict[str, int]


# ==================== SUCCESS PREDICTION SCHEMAS ====================
class PredictionFactor(BaseModel):
    label: str
    impact: str  # "positive" | "negative"
    detail: str


class SuccessPredictionResponse(BaseModel):
    success: bool
    user_id: int
    probability: int  # 0-100
    level: str        # low | medium | high
    positive_factors: List[PredictionFactor]
    negative_factors: List[PredictionFactor]
    context: Dict[str, Any]
    computed_at: str
