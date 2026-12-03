using System.ComponentModel.DataAnnotations;

namespace Backend.Models.DTOs;

public class UpdateProfileRequest
{
    [MaxLength(100)] public string? FirstName { get; set; }
    [MaxLength(100)] public string? LastName { get; set; }

    /// <summary>
    /// Module 35 : identité anonymisée affichée dans le classement d'une
    /// formation. 3-32 caractères alphanumériques/tiret/underscore, validé et
    /// vérifié unique dans UsersController.UpdateProfile (pas ici, l'unicité
    /// nécessite une requête en base).
    /// </summary>
    [MaxLength(32)] public string? Username { get; set; }

    [MaxLength(20)] public string? Phone { get; set; }
    [MaxLength(1000)] public string? Bio { get; set; }
    [MaxLength(100)] public string? Level { get; set; }
    /// <summary>
    /// Ancien nom du champ Level, envoyé par « Compléter le profil » du site jusqu'en décembre 2026
    /// (le niveau n'était alors jamais enregistré). Gardé pour les pages encore en cache.
    /// </summary>
    [MaxLength(100)] public string? CurrentLevel { get; set; }
    [MaxLength(100)] public string? City { get; set; }
    [MaxLength(50)]  public string? LearningStyle { get; set; }
    /// <summary>"fr" ou "en"  langue préférée (UI + emails transactionnels).</summary>
    [MaxLength(5)]   public string? Locale { get; set; }

    /// <summary>Onboarding élève  filière/série (US CompleteProfile).</summary>
    [MaxLength(150)] public string? Specialization { get; set; }
    /// <summary>Onboarding élève  examen ou concours visé.</summary>
    [MaxLength(150)] public string? TargetExam { get; set; }

    /// <summary>Onboarding professeur  matières enseignées (US-PRO-02). Null = inchangé.</summary>
    public List<string>? TeachingSubjects { get; set; }
    /// <summary>Onboarding professeur  niveaux enseignés (US-PRO-02). Null = inchangé.</summary>
    public List<string>? TeachingLevels { get; set; }

    /// <summary>Onboarding parent (Module 15)  objectif libre pour l'enfant/les enfants.</summary>
    [MaxLength(300)] public string? ParentChildObjective { get; set; }
    /// <summary>Onboarding parent (Module 15)  préférence de suivi : "close" | "weekly" | "minimal".</summary>
    [MaxLength(30)] public string? ParentFollowUpPreference { get; set; }

    /// <summary>
    /// Décision 15.3 (arbitrages lot 7, 2026-10-08)  date de naissance,
    /// capturable à l'inscription ou à la complétion de profil, qui fiabilise
    /// la vérification de minorité de l'export RGPD (module 43). Null =
    /// inchangé (pattern identique aux autres champs de ce DTO).
    /// </summary>
    public DateTime? DateOfBirth { get; set; }
}

public class ProfileResponse
{
    public int Id { get; set; }
    /// <summary>Identifiant public (plan UUID, lot 2b) : à utiliser dans les liens.</summary>
    public Guid PublicId { get; set; }
    public string? Email { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Username { get; set; }
    public string? Phone { get; set; }
    public string? Bio { get; set; }
    public string? Level { get; set; }
    public string? City { get; set; }
    public string? Locale { get; set; }
    public string? Specialization { get; set; }
    public string? TargetExam { get; set; }
    public List<string> TeachingSubjects { get; set; } = new();
    public List<string> TeachingLevels { get; set; } = new();
    public string? ParentChildObjective { get; set; }
    public string? ParentFollowUpPreference { get; set; }
    public DateTime? DateOfBirth { get; set; }
    public string? AvatarUrl { get; set; }
    public string? CoverUrl { get; set; }
    public string? Role { get; set; }
    public bool IsEmailVerified { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class ProfileStatisticsResponse
{
    public int TotalCoursesEnrolled { get; set; }
    public int CompletedCourses { get; set; }
    public double AverageScore { get; set; }
    public int TotalTimeSeconds { get; set; }
    public int QuizCompleted { get; set; }

    // Cartes KPI du tableau de bord élève (Dashboard.jsx / Student.tsx).
    // Absentes jusqu'ici : le frontend les lisait déjà, mais l'API ne les
    // renvoyait pas, d'où des cartes vides malgré une activité réelle.
    public int? ScoreDelta { get; set; }
    public int TotalDownloads { get; set; }
    public int WeeklyDownloads { get; set; }
    public List<int> WeeklyDownloadTrend { get; set; } = new();
    public string StudyTimeFormatted { get; set; } = "0 min";
    public string? StudyGoal { get; set; }
    public int CurrentStreak { get; set; }
    public int LongestStreak { get; set; }
    public List<int> StreakTrend { get; set; } = new();
    public List<double> WeeklyStudyHours { get; set; } = new();
    public List<double> MonthlyScores { get; set; } = new();
}

public class ProfileSubscriptionDto
{
    public int Id { get; set; }
    public string? PlanName { get; set; }
    public decimal Price { get; set; }
    public DateTime StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public string? Status { get; set; }
    public int RenewalCount { get; set; }
}

/// <summary>
/// DTO for requesting email change
/// </summary>
public class ChangeEmailRequest
{
    [Required]
    [EmailAddress]
    public string NewEmail { get; set; }
    
    /// <summary>Mot de passe actuel, exigé sauf pour un compte sans mot de passe (connexion Google).</summary>
    [StringLength(200)]
    public string? Password { get; set; }
}

/// <summary>
/// DTO for confirming email change with verification code
/// </summary>
public class ConfirmEmailChangeRequest
{
    [Required]
    [StringLength(10, MinimumLength = 6)]
    public string VerificationCode { get; set; }
}
