# database.py
# Connexion et gestion de la base de données pour le service FastApi
#!/usr/bin/env python3
"""
Module de gestion de la base de données.
Utilise SQLAlchemy ORM pour PostgreSQL avec les schémas ASP.NET.
"""

import os
from sqlalchemy import create_engine, Column, Integer, String, Boolean, Numeric, DateTime, Date, Text, ForeignKey, func, and_, or_, desc, text
from sqlalchemy import JSON
from sqlalchemy.dialects.postgresql import ARRAY, JSONB
from sqlalchemy.ext.declarative import declarative_base
from sqlalchemy.orm import sessionmaker, relationship
from datetime import datetime
import pandas as pd
import logging

logger = logging.getLogger(__name__)

# Base SQLAlchemy
Base = declarative_base()

# ================== MODÈLES MAPPÉS SUR LES TABLES ASP.NET ==================

class Subject(Base):
    """Modèle FastApi mappé sur la table Subjects (ASP.NET)"""
    __tablename__ = 'Subjects'
    
    Id = Column(Integer, primary_key=True)
    Title = Column(String(255), nullable=False)
    Description = Column(String(2000))
    Category = Column(String(100))
    ThumbnailUrl = Column(Text)
    Price = Column(Numeric, nullable=False, default=0)
    IsPublished = Column(Boolean, nullable=False, default=False)
    EnrollmentCount = Column(Integer, nullable=False, default=0)
    AverageRating = Column(Numeric, nullable=False, default=0)
    TotalRatings = Column(Integer, nullable=False, default=0)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    UpdatedAt = Column(DateTime(timezone=True))
    IsDeleted = Column(Boolean, nullable=False, default=False)
    IsFeatured = Column(Boolean, nullable=False, default=False)
    AuthorUserId = Column(Integer, ForeignKey('Users.Id'))

    # Relation avec les contenus
    contents = relationship("CourseContent", back_populates="subject", foreign_keys="CourseContent.SubjectId")


class Exam(Base):
    """Modèle FastApi mappé sur la table Exams (ASP.NET)  l'épreuve PDF
    précise, avec son type de concours, sa durée et son document, distincte
    du Subject générique qui la porte au catalogue."""
    __tablename__ = 'Exams'

    Id = Column(Integer, primary_key=True)
    Title = Column(String(255), nullable=False)
    Description = Column(Text)
    ExamType = Column(String(100), nullable=False)
    Category = Column(String(100), nullable=False)
    Year = Column(Integer, nullable=False)
    Session = Column(String(100))
    Level = Column(String(100))
    # Colonne réelle "Duration" côté .NET ([Column("Duration")] sur Exam.cs) 
    # le nom Python DurationMinutes est gardé pour la lisibilité du code, mais
    # doit être mappé explicitement, sinon SQLAlchemy cherche une colonne
    # "DurationMinutes" qui n'existe pas en base (UndefinedColumn).
    DurationMinutes = Column('Duration', Integer)
    DocumentUrl = Column(Text)
    CorrectionUrl = Column(Text)
    ThumbnailUrl = Column(Text)
    Difficulty = Column(String(50))
    DownloadCount = Column(Integer, nullable=False, default=0)
    IsPublished = Column(Boolean, nullable=False, default=True)
    IsDeleted = Column(Boolean, nullable=False, default=False)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'))
    CreatedAt = Column(DateTime(timezone=True))
    UpdatedAt = Column(DateTime(timezone=True))


class CourseContent(Base):
    """Modèle FastApi mappé sur la table CourseContents (ASP.NET)"""
    __tablename__ = 'CourseContents'
    
    Id = Column(Integer, primary_key=True)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'), nullable=False)
    Title = Column(String(255), nullable=False)
    Description = Column(String(2000))
    VideoUrl = Column(Text)
    DocumentUrl = Column(Text)
    OrderIndex = Column(Integer, nullable=False, default=0)
    DurationMinutes = Column(Integer, nullable=False, default=0)
    IsLocked = Column(Boolean, nullable=False, default=True)
    CreatedByUserId = Column(Integer, ForeignKey('Users.Id'))
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    UpdatedAt = Column(DateTime(timezone=True))

    # Relation inverse avec Subject
    subject = relationship("Subject", back_populates="contents", foreign_keys=[SubjectId])


class User(Base):
    """Modèle FastApi mappé sur la table Users (ASP.NET)"""
    __tablename__ = 'Users'
    
    Id = Column(Integer, primary_key=True)
    Email = Column(String(255), unique=True, nullable=False)
    FirstName = Column(String(100))
    LastName = Column(String(100))
    Role = Column(String(50))
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    # Module 15 (lot 6) : mappings ajoutés pour que le chargement serveur du
    # profil professeur (_load_teacher_profile_data) et la correction du champ
    # "level" mort côté parent (_load_parent_children_data) puissent lire ces
    # colonnes .NET sans repasser par le frontend. Colonnes déjà existantes
    # côté .NET (SQL_AddProfileOnboardingFields.sql) ; ici on ne fait
    # qu'exposer le mapping SQLAlchemy manquant.
    Level = Column(String(100))
    TeachingSubjects = Column(ARRAY(String))
    TeachingLevels = Column(ARRAY(String))
    # Conseils de préparation d'examen dans le chat (01/12/2026) : examen visé
    # et série déclarés à la complétion du profil (SQL_AddProfileOnboardingFields.sql).
    TargetExam = Column(String(150))
    Specialization = Column(String(150))


class TeacherClassStudent(Base):
    """Lecture seule : appartenance d'un élève à une classe (.NET, Module 11).
    Nécessaire pour Module 13 (lot 6) : savoir quels devoirs (Assignment)
    s'appliquent à un enfant donné pour calculer les devoirs en retard."""
    __tablename__ = 'TeacherClassStudents'

    Id = Column(Integer, primary_key=True)
    TeacherClassId = Column(Integer, nullable=False, index=True)
    StudentId = Column(Integer, nullable=False, index=True)


class TeacherClass(Base):
    """Lecture seule : classe d'un professeur (.NET, Module 11, TeacherClass.cs).
    Module 16 (lot 6) : nécessaire pour vérifier qu'un élève ciblé par un
    professeur pour une génération de contenu personnalisée appartient bien
    à une de ses classes, avant d'exploiter son profil (voir
    _assert_teacher_can_target_student, teacher_extra_routes.py)."""
    __tablename__ = 'TeacherClasses'

    Id = Column(Integer, primary_key=True)
    TeacherId = Column(Integer, nullable=False, index=True)


class Assignment(Base):
    """Lecture seule : devoir donné par un professeur à une classe (.NET,
    Module 4/11). Module 13 (lot 6) : base du calcul des devoirs en retard
    dans le contexte parent partagé."""
    __tablename__ = 'Assignments'

    Id = Column(Integer, primary_key=True)
    TeacherId = Column(Integer, nullable=False)
    TeacherClassId = Column(Integer, nullable=False, index=True)
    Title = Column(String(200), nullable=False)
    DueDate = Column(DateTime(timezone=True))
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class Submission(Base):
    """Lecture seule : copie d'un élève pour un devoir (.NET, Module 4).
    Module 13 (lot 6) : détermine si un devoir a déjà été rendu."""
    __tablename__ = 'Submissions'

    Id = Column(Integer, primary_key=True)
    AssignmentId = Column(Integer, ForeignKey('Assignments.Id'), nullable=False, index=True)
    StudentId = Column(Integer, nullable=False, index=True)
    SubmittedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    Status = Column(String(20), nullable=False, default='pending')
    Score = Column(Numeric)


class AcademicRecord(Base):
    """Lecture seule : moyenne scolaire réelle (bulletin d'établissement,
    .NET). Module 13 (lot 6) : extraits de bulletin dans le contexte parent."""
    __tablename__ = 'AcademicRecords'

    Id = Column(Integer, primary_key=True)
    StudentId = Column(Integer, nullable=False, index=True)
    SchoolYear = Column(String(20), nullable=False)
    AverageGrade = Column(Numeric(4, 2), nullable=False)
    UpdatedAt = Column(DateTime(timezone=True))
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class ParentStudentLink(Base):
    """Lecture seule : lien parent-enfant (table .NET). Utilisé pour vérifier
    qu'un appelant a bien le droit de consulter/générer des données pour un
    child_id donné avant toute lecture/écriture côté Python (voir
    parent_alert_routes.py, parent_extra_routes.py)."""
    __tablename__ = 'ParentStudentLinks'

    Id = Column(Integer, primary_key=True)
    ParentId = Column(Integer, nullable=False, index=True)
    StudentId = Column(Integer, nullable=False, index=True)
    Status = Column(String(20), nullable=False)


class Enrollment(Base):
    """Modèle FastApi mappé sur la table Enrollments (ASP.NET)"""
    __tablename__ = 'Enrollments'
    
    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'), nullable=False)
    EnrolledAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    CompletedAt = Column(DateTime(timezone=True))
    ProgressPercentage = Column(Numeric, nullable=False, default=0)
    IsCompleted = Column(Boolean, nullable=False, default=False)
    IsDeleted = Column(Boolean, nullable=False, default=False)


class LearningHistory(Base):
    """Modèle FastApi mappé sur la table LearningHistories (ASP.NET)"""
    __tablename__ = 'LearningHistories'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'), nullable=False)
    ContentId = Column(Integer, ForeignKey('CourseContents.Id'))
    # Noms d'attributs gardés (utilisés par les routes), colonnes réelles de la
    # table : ActionType/Duration/Timestamp/Metadata n'existent pas en base, et
    # toute requête sur ce modèle échouait (analyse de l'élève, coach d'examen).
    ActionType = Column('ActivityType', String(50))  # 'lesson_view', 'quiz_attempt', etc.
    Duration = Column('DurationSeconds', Integer)  # secondes
    Timestamp = Column('ActivityAt', DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    Metadata = Column('EventDetails', Text)  # détails JSON


class Conversation(Base):
    """Modèle FastApi mappé sur la table Conversations (ASP.NET chatbot)"""
    __tablename__ = 'Conversations'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False)
    Title = Column(String(255), nullable=False, default='Nouvelle conversation')
    Tags = Column(Text)
    IsActive = Column(Boolean, nullable=False, default=True)
    LastMessageAt = Column(DateTime(timezone=True))
    MessageCount = Column(Integer, nullable=False, default=0)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    UpdatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    IsDeleted = Column(Boolean, nullable=False, default=False)

    messages = relationship("ChatMessage", back_populates="conversation")


class ChatMessage(Base):
    """Modèle FastApi mappé sur la table Messages (ASP.NET chatbot)"""
    __tablename__ = 'Messages'

    Id = Column(Integer, primary_key=True)
    ConversationId = Column(Integer, ForeignKey('Conversations.Id'), nullable=False)
    Role = Column(String(20), nullable=False)
    Content = Column(Text, nullable=False)
    # Colonne jsonb existante (pièces jointes ; cartes de répétiteurs recommandés par WinAI, type « tutors »).
    Attachments = Column(JSON().with_variant(JSONB(), "postgresql"), nullable=True)
    TokensUsed = Column(Integer)
    GenerationTimeMs = Column(Integer)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    IsDeleted = Column(Boolean, nullable=False, default=False)

    conversation = relationship("Conversation", back_populates="messages")


class QuizExplanation(Base):
    """Cache des explications WinAI pour les erreurs de quiz"""
    __tablename__ = 'QuizExplanations'

    Id = Column(Integer, primary_key=True)
    QuestionHash = Column(String(64), nullable=False, index=True)
    ExplanationText = Column(Text, nullable=False)
    Subject = Column(String(100))
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class QuizAttempt(Base):
    """Modèle FastApi mappé sur la table QuizAttempts (ASP.NET)"""
    __tablename__ = 'QuizAttempts'

    # Pas de colonne "TotalQuestions" : elle n'existe pas sur la vraie table
    # (voir Models/Entities/Quiz.cs côté .NET  seul QuestionCount existe, sur
    # Quizzes, pas sur QuizAttempts). Un ancien modèle l'inventait, ce qui
    # faisait échouer TOUTE requête sur QuizAttempt (UndefinedColumn), y
    # compris celles qui n'utilisaient même pas ce champ.
    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False)
    QuizId = Column(Integer)
    Score = Column(Numeric)
    CorrectAnswers = Column(Integer)
    CompletedAt = Column(DateTime(timezone=True))
    # La table n'a pas de CreatedAt : la date de début est StartedAt. L'attribut
    # garde son nom (utilisé par les routes) mais lit la vraie colonne ; sans
    # ça, toute requête sur QuizAttempt échouait (content-impact en 500).
    CreatedAt = Column('StartedAt', DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class RecommendationFeedbackDB(Base):
    """Feedback utilisateur sur les recommandations  mappé sur RecommendationFeedbacks (.NET)"""
    __tablename__ = 'RecommendationFeedbacks'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'), nullable=False)
    FeedbackType = Column(String(30), nullable=False)  # "not_interested" | "already_seen"
    Context = Column(String(50), nullable=False, default='dashboard')
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class DailyScore(Base):
    """Score journalier agrégé  mappé sur la table DailyScores (.NET)"""
    __tablename__ = 'DailyScores'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False, index=True)
    Date = Column(Date, nullable=False)
    AverageScore = Column(Numeric(5, 2), nullable=False)
    QuizCount = Column(Integer, nullable=False, default=1)
    SubjectId = Column(Integer, nullable=True)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    UpdatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class ExamCoachPlanAI(Base):
    """Plan de révision WinAI  stockage Python indépendant du .NET"""
    __tablename__ = 'ExamCoachPlansAI'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, nullable=False, index=True)
    ExamType = Column(String(100), nullable=False)
    ExamDate = Column(DateTime(timezone=True), nullable=False)
    HoursPerDay = Column(Numeric, nullable=False)
    PlanJson = Column(Text, nullable=False)
    ConfidenceScore = Column(Numeric, nullable=False, default=0.7)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    IsActive = Column(Boolean, nullable=False, default=True)


class ExamCoachPlanNet(Base):
    """Plan de révision  table .NET (ExamCoachController), distincte de
    ExamCoachPlanAI ci-dessus (stockage Python indépendant). Lue en lecture
    seule ici pour le mode veille d'examen parental (ParentWatchModeActivatedAt),
    qui n'existe que côté .NET."""
    __tablename__ = 'ExamCoachPlans'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, nullable=False, index=True)
    ExamType = Column(String(100), nullable=False)
    ExamDate = Column(DateTime(timezone=True), nullable=False)
    IsActive = Column(Boolean, nullable=False, default=True)
    ParentWatchModeActivatedAt = Column(DateTime(timezone=True), nullable=True)
    # Conseils de préparation d'examen dans le chat (01/12/2026) : rythme,
    # séances prévues (PlanJson.weeks[].days[]) et date de création, en lecture.
    HoursPerDay = Column(Numeric)
    PlanJson = Column(JSON().with_variant(JSONB(), "postgresql"))
    CreatedAt = Column(DateTime(timezone=True))


class ExamCoachDayCompletionNet(Base):
    """Jours du plan du Coach d'examen marqués faits (.NET, ExamCoachController.CompleteDay),
    en lecture seule : WinAI situe l'élève par rapport à son plan (avance ou retard)."""
    __tablename__ = 'ExamCoachDayCompletions'

    Id = Column(Integer, primary_key=True)
    PlanId = Column(Integer, nullable=False, index=True)
    DayNumber = Column(Integer, nullable=False)
    CompletedAt = Column(DateTime(timezone=True))


class ParentAlertDB(Base):
    """Historique persistant des alertes WinAI parent  table ParentAlerts créée
    côté .NET (SQL_AddParentAlertAndParentReport.sql). Suffixe DB pour ne pas
    entrer en collision avec le modèle Pydantic AlertItem/ParentAlertsResponse
    de parent_alert_routes.py, qui décrit la forme JSON de la réponse, pas la
    table. Type : "BaissePerformance" | "Inactivite" | "Surmenage" |
    "Felicitations" | "AnxieteExamen". Severity : "Low" | "Medium" | "High"."""
    __tablename__ = 'ParentAlerts'

    Id = Column(Integer, primary_key=True)
    ParentId = Column(Integer, nullable=False, index=True)
    ChildId = Column(Integer, nullable=False, index=True)
    Type = Column(String(30), nullable=False)
    Severity = Column(String(10), nullable=False, default='Low')
    Content = Column(Text, nullable=False)
    IsRead = Column(Boolean, nullable=False, default=False)
    DetectedAt = Column(DateTime(timezone=True), nullable=False)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class QuizMistake(Base):
    """Questions ratées par un élève  mappé sur QuizMistakes (.NET)"""
    __tablename__ = 'QuizMistakes'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False, index=True)
    QuizId = Column(Integer, nullable=True)
    QuizAttemptId = Column(Integer, nullable=True)
    Subject = Column(String(100), nullable=True)
    Question = Column(String(1000), nullable=False)
    GivenAnswer = Column(String(500), nullable=True)
    CorrectAnswer = Column(String(500), nullable=True)
    IsResolved = Column(Boolean, nullable=False, default=False)
    ResolvedAt = Column(DateTime(timezone=True), nullable=True)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class ChatbotContext(Base):
    """Lecture seule : contexte chatbot (.NET, ChatbotContext.cs). Module 16
    (lot 6) : seule colonne lue ici est LearningStyle (VARK), pour le
    brancher dans les générateurs de contenu de quiz et de révision  qui
    ne le lisaient pas du tout jusqu'ici."""
    __tablename__ = 'ChatbotContexts'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, nullable=False, index=True)
    LearningStyle = Column(String(50))


class UserAIMemory(Base):
    """Mémoire persistante WinAI par étudiant  mappé sur UserAIMemories (.NET)"""
    __tablename__ = 'UserAIMemories'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False, index=True)
    MemoryType = Column(String(50), nullable=False)  # learning_preference | understood_topics | struggling_topics | exam_context | motivation_style
    Content = Column(Text, nullable=False)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)
    UpdatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class DownloadHistory(Base):
    """Épreuves consultées/téléchargées  mappé sur DownloadHistories (.NET)"""
    __tablename__ = 'DownloadHistories'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False, index=True)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'), nullable=True)
    ExamId = Column(Integer, nullable=True)
    FileName = Column(String(500), nullable=True)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class Goal(Base):
    """Objectif défini par l'élève  mappé sur Goals (.NET)"""
    __tablename__ = 'Goals'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False, index=True)
    Title = Column(String(255), nullable=True)
    Description = Column(String(1000), nullable=True)
    Type = Column(String(50), nullable=True)
    Progress = Column(Integer, nullable=True)
    Status = Column(String(20), nullable=False, default='active')
    TargetDate = Column(DateTime(timezone=True), nullable=True)
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class StudySession(Base):
    """Session d'étude guidée  mappé sur StudySessions (.NET)"""
    __tablename__ = 'StudySessions'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False, index=True)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'), nullable=False)
    Duration = Column(Integer, nullable=False)  # minutes
    Score = Column(Numeric(5, 2))
    KeyPoints = Column(Text)  # JSON array
    CompletedAt = Column(DateTime(timezone=True))
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class Order(Base):
    """Modèle FastApi mappé sur la table Orders (ASP.NET)."""
    __tablename__ = 'Orders'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'))
    Status = Column(String(50))
    CreatedAt = Column(DateTime(timezone=True), nullable=False, default=datetime.utcnow)


class OrderItem(Base):
    """Modèle FastApi mappé sur la table OrderItems (ASP.NET)."""
    __tablename__ = 'OrderItems'

    Id = Column(Integer, primary_key=True)
    OrderId = Column(Integer, ForeignKey('Orders.Id'), nullable=False)
    SubjectId = Column(Integer, ForeignKey('Subjects.Id'), nullable=False)


class TutorProfile(Base):
    """Profil Mode Tuteur  mappé sur TutorProfiles (.NET, Module 1)."""
    __tablename__ = 'TutorProfiles'

    Id = Column(Integer, primary_key=True)
    UserId = Column(Integer, ForeignKey('Users.Id'), nullable=False, index=True)
    Title = Column(String(150))
    TutorBio = Column(String(300))
    HourlyRateXaf = Column(Numeric(10, 2))
    IsDiplomaVerified = Column(Boolean, nullable=False, default=False)
    IsActive = Column(Boolean, nullable=False, default=False)
    OnboardingStep = Column(Integer, nullable=False, default=0)


class TutorSubject(Base):
    """Matière enseignée en cours particulier  mappé sur TutorSubjects (.NET)."""
    __tablename__ = 'TutorSubjects'

    Id = Column(Integer, primary_key=True)
    TutorProfileId = Column(Integer, ForeignKey('TutorProfiles.Id'), nullable=False, index=True)
    Subject = Column(String(100), nullable=False)


class TutorLevel(Base):
    """Niveau couvert par le tuteur  mappé sur TutorLevels (.NET)."""
    __tablename__ = 'TutorLevels'

    Id = Column(Integer, primary_key=True)
    TutorProfileId = Column(Integer, ForeignKey('TutorProfiles.Id'), nullable=False, index=True)
    Level = Column(String(100), nullable=False)


# ================== INITIALISATION DB ==================

class Database:
    def __init__(self):
        """Initialise la connexion à la base de données."""
        # Configuration PostgreSQL
        user = os.getenv('DB_USER', 'gogivam')
        password = os.getenv('DB_PASSWORD', 'Admin001')
        host = os.getenv('DB_HOST', '172.31.20.230')
        port = os.getenv('DB_PORT', '5432')
        database = os.getenv('DB_NAME', 'winplus_db')
        
        connection_string = f"postgresql://{user}:{password}@{host}:{port}/{database}"
        
        self.engine = create_engine(connection_string, echo=False)
        self.SessionLocal = sessionmaker(autocommit=False, autoflush=False, bind=self.engine)
        logger.info(f"[Database] ✅ Connecté à PostgreSQL: {database}")
    
    # ================== MÉTHODES SUBJECTS ==================
    def get_subject_by_id(self, subject_id: int) -> dict:
        """Récupère une épreuve par son ID"""
        session = self.SessionLocal()
        try:
            subject = session.query(Subject).filter(
                and_(
                    Subject.Id == subject_id,
                    Subject.IsPublished == True,
                    Subject.IsDeleted == False
                )
            ).first()
            
            if not subject:
                return None
            
            return {
                'id': subject.Id,
                'title': subject.Title,
                'description': subject.Description,
                'category': subject.Category,
                'thumbnailUrl': subject.ThumbnailUrl,
                'price': float(subject.Price),
                'averageRating': float(subject.AverageRating),
                'totalRatings': subject.TotalRatings,
                'enrollmentCount': subject.EnrollmentCount,
                'isFeatured': subject.IsFeatured
            }
        finally:
            session.close()
    
    def get_all_subjects(self, filters: dict = None) -> list:
        """Récupère toutes les épreuves avec filtres optionnels"""
        session = self.SessionLocal()
        try:
            query = session.query(Subject).filter(
                and_(
                    Subject.IsPublished == True,
                    Subject.IsDeleted == False
                )
            )
            
            if filters:
                if 'category' in filters:
                    query = query.filter(Subject.Category == filters['category'])
                if 'search' in filters:
                    search_pattern = f"%{filters['search']}%"
                    query = query.filter(
                        or_(
                            Subject.Title.ilike(search_pattern),
                            Subject.Description.ilike(search_pattern)
                        )
                    )
                if 'featured' in filters and filters['featured']:
                    query = query.filter(Subject.IsFeatured == True)
            
            subjects = query.all()
            
            return [{
                'id': s.Id,
                'title': s.Title,
                'description': s.Description,
                'category': s.Category,
                'thumbnailUrl': s.ThumbnailUrl,
                'price': float(s.Price),
                'averageRating': float(s.AverageRating),
                'totalRatings': s.TotalRatings,
                'enrollmentCount': s.EnrollmentCount,
                'isFeatured': s.IsFeatured
            } for s in subjects]
        finally:
            session.close()
    
    def get_subjects_by_category(self, category: str) -> list:
        """Récupère les épreuves d'une catégorie"""
        return self.get_all_subjects({'category': category})
    
    def get_popular_subjects(self, limit: int = 10) -> list:
        """Récupère les épreuves populaires"""
        session = self.SessionLocal()
        try:
            subjects = session.query(Subject).filter(
                and_(
                    Subject.IsPublished == True,
                    Subject.IsDeleted == False
                )
            ).order_by(
                desc(Subject.EnrollmentCount),
                desc(Subject.AverageRating)
            ).limit(limit).all()
            
            return [{
                'id': s.Id,
                'title': s.Title,
                'description': s.Description,
                'category': s.Category,
                'price': float(s.Price),
                'enrollmentCount': s.EnrollmentCount,
                'averageRating': float(s.AverageRating)
            } for s in subjects]
        finally:
            session.close()
    
    # ================== MÉTHODES COURSE CONTENTS ==================
    def get_course_contents(self, subject_id: int) -> list:
        """Récupère les contenus d'une épreuve"""
        session = self.SessionLocal()
        try:
            contents = session.query(CourseContent).filter(
                CourseContent.SubjectId == subject_id
            ).order_by(CourseContent.OrderIndex).all()
            
            # Module 44 (décision §11.4) : l'adresse du fichier d'un livre ne
            # sort plus dans une réponse d'API ; seule sa disponibilité est
            # indiquée. Le document se consulte via la visionneuse
            # (GET /api/subjects/{id}/view côté .NET).
            return [{
                'id': c.Id,
                'title': c.Title,
                'description': c.Description,
                'videoUrl': c.VideoUrl,
                'hasDocument': bool(c.DocumentUrl),
                'orderIndex': c.OrderIndex,
                'durationMinutes': c.DurationMinutes,
                'isLocked': c.IsLocked
            } for c in contents]
        finally:
            session.close()
    
    # ================== MÉTHODES CATÉGORIES ==================
    def get_categories(self) -> list:
        """Récupère toutes les catégories uniques"""
        session = self.SessionLocal()
        try:
            categories = session.query(
                Subject.Category,
                func.count(Subject.Id).label('count')
            ).filter(
                and_(
                    Subject.Category.isnot(None),
                    Subject.IsPublished == True,
                    Subject.IsDeleted == False
                )
            ).group_by(Subject.Category).all()
            
            return [{
                'name': cat.Category,
                'count': cat.count
            } for cat in categories]
        finally:
            session.close()
    
    # ================== MÉTHODES UTILISATEURS & PROGRESSION ==================
    def get_user_enrollments(self, user_id: int) -> list:
        """Récupère tous les enrollments d'un utilisateur avec données complètes"""
        session = self.SessionLocal()
        try:
            enrollments = session.query(
                Enrollment,
                Subject.Title,
                Subject.Category,
                Subject.Description,
                func.count(CourseContent.Id).label('total_contents')
            ).join(Subject, Enrollment.SubjectId == Subject.Id)\
            .outerjoin(CourseContent, Subject.Id == CourseContent.SubjectId)\
            .filter(
                and_(
                    Enrollment.UserId == user_id,
                    Enrollment.IsDeleted == False
                )
            ).group_by(
                Enrollment.Id,
                Subject.Id
            ).all()
            
            result = []
            for e in enrollments:
                result.append({
                    'enrollment_id': e.Enrollment.Id,
                    'subject_id': e.Enrollment.SubjectId,
                    'subject_title': e.Title,
                    'subject_category': e.Category,
                    'subject_description': e.Description,
                    'progress_percentage': float(e.Enrollment.ProgressPercentage or 0),
                    'is_completed': e.Enrollment.IsCompleted,
                    'enrolled_at': e.Enrollment.EnrolledAt.isoformat() if e.Enrollment.EnrolledAt else None,
                    'completed_at': e.Enrollment.CompletedAt.isoformat() if e.Enrollment.CompletedAt else None,
                    'total_contents': e.total_contents or 0
                })
            return result
        finally:
            session.close()
    
    def get_user_learning_history(self, user_id: int, limit: int = 100) -> list:
        """Récupère l'historique d'apprentissage d'un utilisateur"""
        session = self.SessionLocal()
        try:
            histories = session.query(
                LearningHistory,
                Subject.Title,
                CourseContent.Title
            ).outerjoin(Subject, LearningHistory.SubjectId == Subject.Id)\
            .outerjoin(CourseContent, LearningHistory.ContentId == CourseContent.Id)\
            .filter(LearningHistory.UserId == user_id)\
            .order_by(desc(LearningHistory.Timestamp))\
            .limit(limit).all()
            
            result = []
            for h in histories:
                result.append({
                    'id': h.LearningHistory.Id,
                    'subject_id': h.LearningHistory.SubjectId,
                    'subject_title': h.Title,
                    'content_id': h.LearningHistory.ContentId,
                    'content_title': h.LearningHistory.__dict__.get('content_title'),
                    'action_type': h.LearningHistory.ActionType,
                    'duration_seconds': h.LearningHistory.Duration or 0,
                    'timestamp': h.LearningHistory.Timestamp.isoformat()
                })
            return result
        finally:
            session.close()
    
    def get_user_progress_stats(self, user_id: int) -> dict:
        """Calcule les statistiques de progression d'un utilisateur.

        S'appuie sur Enrollments quand ils existent (parcours "Formations"),
        mais la quasi-totalité des élèves n'utilise que le catalogue
        d'épreuves et n'a donc AUCUNE ligne Enrollment : renvoyer des
        statistiques nulles dans ce cas cassait silencieusement toute
        fonctionnalité basée dessus (ex: mode évaluation "Mon Parcours", qui
        renvoyait 404 même pour un élève très actif). On retombe donc sur les
        vraies traces d'activité (StudySessions, QuizMistakes, téléchargements)
        quand Enrollments est vide.
        """
        session = self.SessionLocal()
        try:
            # Stats des enrollments
            enrollments = session.query(Enrollment).filter(
                and_(
                    Enrollment.UserId == user_id,
                    Enrollment.IsDeleted == False
                )
            ).all()

            if not enrollments:
                return self._get_progress_stats_from_activity(session, user_id)

            total_enrolled = len(enrollments)
            completed = sum(1 for e in enrollments if e.IsCompleted)
            avg_progress = sum(float(e.ProgressPercentage or 0) for e in enrollments) / total_enrolled if total_enrolled > 0 else 0
            
            # Stats de l'historique d'apprentissage
            learning_history = session.query(LearningHistory).filter(
                LearningHistory.UserId == user_id
            ).all()
            
            total_learning_time = sum(h.Duration or 0 for h in learning_history) // 60  # en minutes
            learning_frequency = len(learning_history)
            
            # Sujets avec la meilleure progression (forces)
            top_subjects = sorted(
                enrollments,
                key=lambda e: float(e.ProgressPercentage or 0),
                reverse=True
            )[:3]
            
            strengths = [
                session.query(Subject).get(e.SubjectId).Title 
                for e in top_subjects 
                if session.query(Subject).get(e.SubjectId)
            ]
            
            # Sujets avec la moins bonne progression (faiblesses)
            weak_subjects = sorted(
                enrollments,
                key=lambda e: float(e.ProgressPercentage or 0)
            )[:3]
            
            weak_areas = [
                session.query(Subject).get(e.SubjectId).Title 
                for e in weak_subjects 
                if float(e.ProgressPercentage or 0) < 80
                and session.query(Subject).get(e.SubjectId)
            ]
            
            return {
                'total_enrolled_subjects': total_enrolled,
                'completed_subjects': completed,
                'average_progress': round(avg_progress, 2),
                'total_learning_time_minutes': total_learning_time,
                'learning_frequency': learning_frequency,
                'strengths': strengths,
                'weak_areas': weak_areas
            }
        finally:
            session.close()

    def _get_progress_stats_from_activity(self, session, user_id: int) -> dict:
        """Repli de get_user_progress_stats() quand l'élève n'a aucun
        Enrollment (cas normal pour un usage catalogue d'épreuves) : dérive
        les mêmes indicateurs de StudySessions (score par matière),
        QuizMistakes (matières à renforcer) et DownloadHistories (matières
        engagées). Ne referme pas la session : appelée depuis
        get_user_progress_stats() qui gère déjà le `finally`.
        """
        study_sessions = session.query(StudySession).filter(StudySession.UserId == user_id).all()
        mistakes = session.query(QuizMistake).filter(QuizMistake.UserId == user_id).all()
        downloads = session.query(DownloadHistory).filter(DownloadHistory.UserId == user_id).all()

        total_learning_time = sum(s.Duration or 0 for s in study_sessions)
        learning_frequency = len(study_sessions) + len(mistakes) + len(downloads)

        # Score moyen par matière à partir des sessions guidées notées.
        scores_by_subject: dict = {}
        for s in study_sessions:
            if s.Score is not None and s.SubjectId is not None:
                scores_by_subject.setdefault(s.SubjectId, []).append(float(s.Score))
        subject_avg = {sid: sum(v) / len(v) for sid, v in scores_by_subject.items()}

        def subject_title(subject_id: int):
            subj = session.query(Subject).get(subject_id)
            return subj.Title if subj else None

        ranked_desc = sorted(subject_avg.items(), key=lambda kv: kv[1], reverse=True)
        strengths = [title for sid, _ in ranked_desc[:3] if (title := subject_title(sid))]

        ranked_asc = sorted(subject_avg.items(), key=lambda kv: kv[1])
        weak_areas = [title for sid, avg in ranked_asc[:3] if avg < 80 and (title := subject_title(sid))]

        # Pas encore de session notée : les matières où l'élève se trompe le
        # plus en quiz sont un signal de faiblesse au moins aussi pertinent.
        if not weak_areas and mistakes:
            mistake_counts: dict = {}
            for m in mistakes:
                if m.Subject:
                    mistake_counts[m.Subject] = mistake_counts.get(m.Subject, 0) + 1
            weak_areas = [s for s, _ in sorted(mistake_counts.items(), key=lambda kv: kv[1], reverse=True)[:3]]

        engaged_subject_ids = {d.SubjectId for d in downloads if d.SubjectId} | set(scores_by_subject.keys())

        return {
            'total_enrolled_subjects': len(engaged_subject_ids),
            'completed_subjects': sum(1 for avg in subject_avg.values() if avg >= 80),
            'average_progress': round(sum(subject_avg.values()) / len(subject_avg), 2) if subject_avg else 0.0,
            'total_learning_time_minutes': total_learning_time,
            'learning_frequency': learning_frequency,
            'strengths': strengths,
            'weak_areas': weak_areas,
        }

    def get_user_learning_style(self, user_id: int) -> str | None:
        """Retourne le style d'apprentissage depuis ChatbotContexts (visual/auditory/reading_writing/kinesthetic)"""
        session = self.SessionLocal()
        try:
            row = session.execute(
                text('SELECT "LearningStyle" FROM "ChatbotContexts" WHERE "UserId" = :uid LIMIT 1'),
                {'uid': user_id}
            ).fetchone()
            return row[0] if row else None
        except Exception as e:
            logger.warning(f"[DB] get_user_learning_style: {e}")
            return None
        finally:
            session.close()

    def get_subjects_format_map(self) -> dict:
        """Retourne {subject_id: {'video_count': int, 'doc_count': int}} pour le boost learning style"""
        session = self.SessionLocal()
        try:
            rows = session.execute(text(
                'SELECT "SubjectId", '
                'COUNT(CASE WHEN "VideoUrl" IS NOT NULL AND "VideoUrl" != \'\' THEN 1 END) AS video_count, '
                'COUNT(CASE WHEN "DocumentUrl" IS NOT NULL AND "DocumentUrl" != \'\' THEN 1 END) AS doc_count '
                'FROM "CourseContents" GROUP BY "SubjectId"'
            )).fetchall()
            return {r[0]: {'video_count': r[1] or 0, 'doc_count': r[2] or 0} for r in rows}
        except Exception as e:
            logger.warning(f"[DB] get_subjects_format_map: {e}")
            return {}
        finally:
            session.close()

    def get_subject_completion_data(self, subject_id: int) -> dict:
        """Récupère les données de complétion d'un sujet"""
        session = self.SessionLocal()
        try:
            subject = session.query(Subject).get(subject_id)
            if not subject:
                return None
            
            enrollments = session.query(Enrollment).filter(
                and_(
                    Enrollment.SubjectId == subject_id,
                    Enrollment.IsDeleted == False
                )
            ).all()
            
            total_enrollments = len(enrollments)
            completions = sum(1 for e in enrollments if e.IsCompleted)
            avg_progress = sum(float(e.ProgressPercentage or 0) for e in enrollments) / total_enrollments if total_enrollments > 0 else 0
            
            return {
                'subject_id': subject_id,
                'subject_title': subject.Title,
                'total_enrollments': total_enrollments,
                'completions': completions,
                'completion_rate': round(completions / total_enrollments * 100 if total_enrollments > 0 else 0, 2),
                'average_progress': round(avg_progress, 2),
                'category': subject.Category
            }
        finally:
            session.close()
    
    # ================== UTILITY ==================
    def get_session(self):
        """Retourne une session SQLAlchemy"""
        return self.SessionLocal()


def get_db():
    """Dépendance pour obtenir une session DB"""
    db = Database()
    session = db.get_session()
    try:
        yield session
    finally:
        session.close()


def init_db():
    """Initialise les tables (migrations)"""
    Base.metadata.create_all(bind=Database().engine)
    logger.info("[Database] ✅ Tables initialisées")


if __name__ == "__main__":
    # Test de connexion
    logging.basicConfig(level=logging.INFO)
    init_db()