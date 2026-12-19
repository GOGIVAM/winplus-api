namespace Backend.Models.Entities;

using System.ComponentModel.DataAnnotations;

/// <summary>
/// User entity - represents a user profile in the application
/// </summary>
public class User : IHasPublicId
{
    public int Id { get; set; }

    /// <summary>Identifiant public (plan UUID, lot 2b) : exposé aux clients à la place de l'entier, qui révélait le
    /// nombre de comptes et servait de cible. Le jeton garde l'identifiant entier (usage interne).</summary>
    public Guid PublicId { get; set; } = Guid.NewGuid();
    
    [System.Text.Json.Serialization.JsonIgnore] // audit des accès du 28/11/2026
    public string? CognitoId { get; set; } // Optional - for Cognito users
    
    public required string Email { get; set; }
    
    [System.Text.Json.Serialization.JsonIgnore] // audit des accès du 28/11/2026
    public string? PasswordHash { get; set; } // For local authentication
    
    public string? FirstName { get; set; }
    
    public string? LastName { get; set; }

    /// <summary>
    /// Module 35 : identité anonymisée affichée dans le classement d'une
    /// formation aux autres élèves (le professeur, lui, voit toujours
    /// FirstName/LastName). Facultatif, choisi par l'utilisateur.
    ///
    /// Risque de collision documenté (lot 4) : le Module 15 (profils,
    /// lot 6, pas encore livré) pourrait vouloir introduire son propre champ
    /// d'identité à l'onboarding. Au moment de cette implémentation, aucun
    /// champ "Username"/"DisplayName" n'existe ailleurs dans ce fichier : à
    /// coordonner avec le Module 15 avant de livrer l'onboarding, pour ne
    /// pas créer deux champs concurrents.
    /// </summary>
    [MaxLength(32)]
    public string? Username { get; set; }

    public string? Phone { get; set; }

    [MaxLength(50)]
    public string Role { get; set; } = "student"; // student, teacher, parent, admin

    public bool IsEmailVerified { get; set; } = false;

    public DateTime? VerifiedAt { get; set; }

    public DateTime? LastLoginAt { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] // audit des accès du 28/11/2026
    public string? VerificationCode { get; set; } // Code temporaire pour vérifier l'email

    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? VerificationCodeExpiredAt { get; set; } // Expiration du code
    
    public string? ProfileImageUrl { get; set; }
    
    [MaxLength(500)]
    public string? AvatarUrl { get; set; } // Avatar URL for profile picture

    [MaxLength(500)]
    public string? CoverUrl { get; set; } // Image de couverture du profil
    
    public string? Bio { get; set; }

    [MaxLength(100)]
    public string? Level { get; set; }

    [MaxLength(100)]
    public string? City { get; set; }

    /// <summary>
    /// Lot 10.8 : pays de l'utilisateur (ISO 3166-1 alpha-2), déduit de
    /// l'indicatif du téléphone à l'inscription ; null si inconnu.
    /// </summary>
    [MaxLength(2)]
    public string? Country { get; set; }

    /// <summary>Langue préférée : "fr" ou "en". Pilote l'UI (web/mobile) et les emails transactionnels.</summary>
    [MaxLength(5)]
    public string Locale { get; set; } = "fr";

    /// <summary>Filière/série déclarée par un élève à la complétion de profil (US onboarding élève).</summary>
    [MaxLength(150)]
    public string? Specialization { get; set; }

    /// <summary>Examen ou concours visé, déclaré par un élève à la complétion de profil.</summary>
    [MaxLength(150)]
    public string? TargetExam { get; set; }

    /// <summary>
    /// Décision 15.3 (arbitrages lot 7, 2026-10-08) : champ additif, nullable,
    /// capturable à l'inscription ou à la complétion de profil (web et
    /// mobile). Sert à fiabiliser la vérification de minorité de l'export
    /// RGPD (module 43) : en son absence, le comportement précédent est
    /// conservé à l'identique (export autorisé, `minorityVerified:false`,
    /// jamais de blocage sur ce seul motif). Ne remplace ni ne renomme aucune
    /// colonne existante.
    /// </summary>
    public DateTime? DateOfBirth { get; set; }

    /// <summary>
    /// Matières enseignées déclarées par un professeur (Role = "teacher") à la complétion
    /// de profil  US-PRO-02. Indépendant du mode Répétiteur (voir TutorProfile.Subjects) :
    /// sert de base au profil "Professeur Catalogue" et peut préremplir l'onboarding
    /// Répétiteur si l'utilisateur active ce mode plus tard.
    /// </summary>
    public List<string> TeachingSubjects { get; set; } = new();

    /// <summary>Niveaux enseignés déclarés par un professeur  US-PRO-02.</summary>
    public List<string> TeachingLevels { get; set; } = new();

    /// <summary>
    /// Module 15 (lot 6) : onboarding parent, jusqu'ici inexistant (le parent
    /// était redirigé directement vers son espace, voir CompleteProfile.tsx).
    /// Objectif libre déclaré pour un ou plusieurs enfants à l'inscription.
    /// Champ simple sur User, à l'image de Specialization/TargetExam pour
    /// l'élève : ne duplique pas Goal.cs (proposition d'objectif ciblée sur
    /// un enfant déjà lié), nécessaire car un parent peut faire l'onboarding
    /// avant d'avoir lié le moindre enfant.
    /// </summary>
    [MaxLength(300)]
    public string? ParentChildObjective { get; set; }

    /// <summary>
    /// Module 15 : préférence de suivi déclarée à l'onboarding parent.
    /// Valeurs attendues : "close" (suivi rapproché), "weekly" (rapport
    /// hebdomadaire seulement) ou "minimal". Facultatif, non bloquant.
    /// </summary>
    [MaxLength(30)]
    public string? ParentFollowUpPreference { get; set; }

    /// <summary>Parent : reçoit le rapport hebdomadaire par e-mail (avant le 26/11/2026 : JSON dans Bio).</summary>
    public bool ParentWeeklyReport { get; set; }

    /// <summary>Parent : comparaison entre ses enfants affichée (null = choix jamais fait).</summary>
    public bool? ParentChildrenComparison { get; set; }

    /// <summary>
    /// Institution rattachée (comptes institution et leurs élèves).
    /// Avant cette colonne, le dashboard institution utilisait l'id de
    /// l'utilisateur comme id d'établissement : les KPIs ne pouvaient pas
    /// être justes.
    /// </summary>
    public int? InstitutionId { get; set; }

    public bool IsActive { get; set; } = true;
    
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    
    public DateTime? UpdatedAt { get; set; }

    public bool IsDeleted { get; set; } = false;
    
    public string? DeletedBy { get; set; } // Audit: qui a supprimé
    
    public int? DeletedByUserId { get; set; } // UserId qui a supprimé (for audit trail)
    
    /// <summary>Dernière reconfirmation périodique validée (mobile  style WhatsApp, tous les 30-45j)</summary>
    public DateTime? LastPeriodicConfirmAt { get; set; }

    // Email change workflow
    public string? PendingEmail { get; set; } // New email pending verification
    [System.Text.Json.Serialization.JsonIgnore] // audit des accès du 28/11/2026
    public string? EmailChangeToken { get; set; } // Verification token for email change
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? EmailChangeTokenExpiry { get; set; } // Expiry of verification token
    
    /// <summary>
    /// Lot 10.3 : première et dernière source d'acquisition connues (gclid,
    /// utm, consentement), selon le consentement du visiteur. Jamais renvoyées
    /// par l'API.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public MarketingAttribution? FirstTouch { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public MarketingAttribution? LastTouch { get; set; }

    /// <summary>
    /// Choix sur les cookies (19/12/2026), refus compris : gardé sur le compte pour ne plus
    /// redemander à chaque visite quand le navigateur a effacé sa mémoire (Safari, navigateurs
    /// intégrés, autre appareil). Null tant que le compte n'a rien choisi.
    /// Migrations/SQL_UserCookieConsent.sql.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? CookieConsentAnalytics { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? CookieConsentAds { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? CookieConsentAt { get; set; }

    // Navigation properties
    public ICollection<Enrollment> Enrollments { get; set; } = new List<Enrollment>();
    
    public ICollection<CartItem> CartItems { get; set; } = new List<CartItem>();
    
    public ICollection<Order> Orders { get; set; } = new List<Order>();
    
    public ICollection<Payment> Payments { get; set; } = new List<Payment>();
    
    public ICollection<Favorite> Favorites { get; set; } = new List<Favorite>();
    
    public ICollection<FavoriteCollection> FavoriteCollections { get; set; } = new List<FavoriteCollection>();
    
    public ICollection<LearningHistory> LearningHistories { get; set; } = new List<LearningHistory>();
    
    public ICollection<Notification> Notifications { get; set; } = new List<Notification>();
    
    public ICollection<AnalyticsEvent> AnalyticsEvents { get; set; } = new List<AnalyticsEvent>();
    
    public ICollection<PromoCode> CreatedPromoCodes { get; set; } = new List<PromoCode>();
    
    public ICollection<PromoCodeUsage> PromoCodeUsages { get; set; } = new List<PromoCodeUsage>();
    
    public ICollection<Certificate> Certificates { get; set; } = new List<Certificate>();

    // Learning Resources Navigation properties
    public ICollection<QuizAttempt> QuizAttempts { get; set; } = new List<QuizAttempt>();
    
    public ICollection<RevisionEnrollment> RevisionEnrollments { get; set; } = new List<RevisionEnrollment>();

    // Authentication & Security Navigation properties
    public ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
    
    public ICollection<DeviceInfo> DeviceInfos { get; set; } = new List<DeviceInfo>();
    
    public ICollection<EmailVerificationToken> EmailVerificationTokens { get; set; } = new List<EmailVerificationToken>();
    
    public ICollection<PasswordResetToken> PasswordResetTokens { get; set; } = new List<PasswordResetToken>();
    
    public TwoFactorToken? TwoFactorToken { get; set; }
    
    public ICollection<OAuthAccount> OAuthAccounts { get; set; } = new List<OAuthAccount>();
    
    public ICollection<UserSession> Sessions { get; set; } = new List<UserSession>();
    
    public ICollection<Subscription> Subscriptions { get; set; } = new List<Subscription>();
}
