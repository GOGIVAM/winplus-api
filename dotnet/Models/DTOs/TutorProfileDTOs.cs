namespace Backend.Models.DTOs;

/// <summary>Profil répétiteur complet, tel que renvoyé au professeur (édition) ou à un élève (fiche publique).</summary>
public class TutorProfileDto
{
    public int Id { get; set; }
    /// <summary>Identifiant public (plan UUID, lot 3b) : à utiliser dans les liens.</summary>
    public Guid PublicId { get; set; }
    /// <summary>Libellé de l'adresse /tuteurs/&lt;slug&gt;-&lt;publicId&gt; (plan UUID, lot 3a) : tiré du nom affiché, pour la lecture seulement ; seul publicId identifie le tuteur.</summary>
    public string Slug { get; set; } = "tuteur";
    public int UserId { get; set; }
    public string? FullName { get; set; }
    public string? AvatarUrl { get; set; }
    public string? Title { get; set; }
    public string? TutorBio { get; set; }
    public string? VideoUrl { get; set; }
    public string? TeachingStyle { get; set; }

    public decimal? HourlyRateXaf { get; set; }
    public bool TrialSessionEnabled { get; set; }
    public decimal? TrialSessionPriceXaf { get; set; }

    public bool OffersAtStudentHome { get; set; }
    public bool OffersAtTutorHome { get; set; }
    public bool OffersOnline { get; set; }
    public bool OffersNeutralPlace { get; set; }
    public string? TutorHomeAddressHint { get; set; }

    public int NoticeHours { get; set; }
    public int? MaxSessionsPerWeek { get; set; }
    public bool IsOnVacation { get; set; }

    public int FullRefundHours { get; set; }
    public int PartialRefundPercent { get; set; }
    public int NoRefundHours { get; set; }

    /// <summary>Badge facultatif (diplôme validé, module 28) ; sans effet sur le présentiel depuis le 9.5.</summary>
    public bool IsDiplomaVerified { get; set; }

    // ── Présentiel (lot 9.5, 17.11 / 17.12) ──
    /// <summary>Vérifié pour le présentiel (au moins une voie valide).</summary>
    public bool IsInPersonVerified { get; set; }
    /// <summary>Présentiel suspendu (seuil de signalements) jusqu'à l'examen d'un admin.</summary>
    public bool InPersonSuspended { get; set; }
    /// <summary>Présentiel possible maintenant (vérifié et non suspendu).</summary>
    public bool InPersonAllowed { get; set; }
    /// <summary>Propriétaire seulement : pourquoi le présentiel est indisponible.</summary>
    public string? InPersonBlockedReason { get; set; }
    /// <summary>Propriétaire seulement : voies valides (identity, interview, institution).</summary>
    public List<string> InPersonVerificationRoutes { get; set; } = new();
    /// <summary>Institutions qui cautionnent le tuteur (badge « Caution : … »).</summary>
    public List<string> EndorsedByInstitutions { get; set; } = new();

    // ── Lot 9.5 (17.17) : choix présentiels ENREGISTRÉS, propriétaire seulement ──
    // Conservés même si le tuteur n'est pas vérifié (ou est suspendu) ; inactifs
    // tant que InPersonAllowed est faux, actifs d'eux-mêmes ensuite. Les champs
    // OffersAtStudentHome/OffersAtTutorHome/OffersNeutralPlace restent les modes
    // EFFECTIFS. null dans la vue publique.
    public bool? SavedOffersAtStudentHome { get; set; }
    public bool? SavedOffersAtTutorHome { get; set; }
    public bool? SavedOffersNeutralPlace { get; set; }

    /// <summary>≥10 séances marquées "Effectuée".</summary>
    public bool IsExperienced { get; set; }
    /// <summary>≥80% des demandes reçues acceptées/refusées avant expiration (sur au moins 5 demandes).</summary>
    public bool IsHighlyResponsive { get; set; }
    public double? AverageRating { get; set; }
    public int ReviewCount { get; set; }

    public bool IsActive { get; set; }
    public int OnboardingStep { get; set; }
    public int CompletionScore { get; set; }
    /// <summary>Propriétaire seulement : actif, hors vacances et minimum rempli, donc visible dans la recherche.
    /// Absent (null) sur une fiche publique.</summary>
    public bool? IsListedInSearch { get; set; }
    /// <summary>T7 : fiche publique vue par un compte connecté : peut-il réserver une séance d'essai avec ce
    /// répétiteur (essai proposé, aucune réservation antérieure) ? Absent pour un visiteur.</summary>
    public bool? TrialEligible { get; set; }

    public List<string> Subjects { get; set; } = new();
    public List<string> Levels { get; set; } = new();
    public List<string> Specialties { get; set; } = new();
    public List<TutorZoneDto> InterventionZones { get; set; } = new();
    public List<TutorPackageDto> Packages { get; set; } = new();
    public List<TutorAvailabilitySlotDto> AvailabilitySlots { get; set; } = new();
    public TutorVerificationDocumentDto? PendingOrLatestDocument { get; set; }

    // ── Grille tarifaire (lot 9.1) : publique, l'élève voit comment son prix est construit ──
    public List<TutorRateDto> Rates { get; set; } = new();
    public List<TutorRateModifierDto> RateModifiers { get; set; } = new();
    public List<TutorDurationDiscountDto> DurationDiscounts { get; set; } = new();
    /// <summary>Plus bas tarif de base de la grille (ou HourlyRateXaf) : « à partir de ».</summary>
    public decimal? FromHourlyRateXaf { get; set; }
    /// <summary>« À partir de » en présentiel : prix en ligne / 0,7 (le cours en ligne coûte 30 % de moins).</summary>
    public decimal? FromInPersonHourlyRateXaf { get; set; }

    // ── Séances de groupe (lot 9.3) ──
    /// <summary>null (pas de groupe) | per_student | flat.</summary>
    public string? GroupPricingMethod { get; set; }
    /// <summary>Taille maximale d'un groupe ; 1 = séances individuelles seulement.</summary>
    public int MaxGroupSize { get; set; } = 1;
    public int? GroupFlatPricePercent { get; set; }
    public List<TutorGroupDiscountDto> GroupDiscounts { get; set; } = new();

    // ── Engagement mensuel (lot 9.4) : offre du tuteur (TutorPackage Kind = monthly) ──
    public bool MonthlyEnabled { get; set; }
    /// <summary>Remise mensuelle 0 à 30 %.</summary>
    public int MonthlyDiscountPercent { get; set; }
    public int MonthlyMaxDiscountPercent { get; set; } = Backend.Models.Entities.TutorPackageKinds.MaxMonthlyDiscountPercent;

    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class TutorZoneDto
{
    public int? Id { get; set; }
    public string City { get; set; } = null!;
    public string? Quartier { get; set; }
}

public class TutorPackageDto
{
    public int? Id { get; set; }
    public string Name { get; set; } = null!;
    public int SessionsCount { get; set; }
    public decimal TotalPriceXaf { get; set; }
    public bool IsActive { get; set; } = true;
}

public class TutorAvailabilitySlotDto
{
    public int? Id { get; set; }
    public int DayOfWeek { get; set; }
    /// <summary>Format "HH:mm".</summary>
    public string StartTime { get; set; } = null!;
    public string EndTime { get; set; } = null!;
    public bool IsActive { get; set; } = true;
}

/// <summary>Tarif de base (17.3) : Subject/Mode null = « toutes les matières » / « tous les modes ».</summary>
public class TutorRateDto
{
    public int? Id { get; set; }
    public string? Subject { get; set; }
    /// <summary>"online" | "in_person" | null.</summary>
    public string? Mode { get; set; }
    public decimal HourlyRateXaf { get; set; }
}

/// <summary>Modulation par créneau (17.3).</summary>
public class TutorRateModifierDto
{
    public int? Id { get; set; }
    public string Label { get; set; } = "";
    /// <summary>0 = dimanche … 6 = samedi ; liste vide = tous les jours.</summary>
    public List<int> DaysOfWeek { get; set; } = new();
    /// <summary>"HH:mm" ; null avec EndTime null = toute la journée.</summary>
    public string? StartTime { get; set; }
    public string? EndTime { get; set; }
    /// <summary>De -50 à +100.</summary>
    public int PercentAdjustment { get; set; }
}

/// <summary>Palier de dégressivité (17.3).</summary>
public class TutorDurationDiscountDto
{
    public int? Id { get; set; }
    public int MinDurationMinutes { get; set; }
    public int PercentDiscount { get; set; }
}

/// <summary>Palier de prix de groupe par élève (lot 9.3).</summary>
public class TutorGroupDiscountDto
{
    public int? Id { get; set; }
    public int MinGroupSize { get; set; }
    public int PercentDiscount { get; set; }
}

public class TutorVerificationDocumentDto
{
    public int Id { get; set; }
    public string DocumentUrl { get; set; } = null!;
    public string Status { get; set; } = null!;
    public string? RejectionReason { get; set; }
    public DateTime SubmittedAt { get; set; }
    public DateTime? ReviewedAt { get; set; }
}

/// <summary>
/// Corps des étapes 1 à 4 de l'onboarding (US-PRO-05) : chaque étape est
/// sauvegardée indépendamment, tous les champs sont donc optionnels  seuls
/// ceux fournis sont mis à jour (upsert partiel).
/// </summary>
public class UpdateTutorProfileRequestDto
{
    /// <summary>Champs à remettre à vide : hourlyRate, trialSessionPrice, maxSessionsPerWeek, videoUrl, title,
    /// tutorBio, teachingStyle, tutorHomeAddressHint (appliqué avant les autres valeurs du corps).</summary>
    public List<string>? Clear { get; set; }
    public string? Title { get; set; }
    public string? TutorBio { get; set; }
    public string? VideoUrl { get; set; }
    public string? TeachingStyle { get; set; }

    public List<string>? Subjects { get; set; }
    public List<string>? Levels { get; set; }
    public List<string>? Specialties { get; set; }

    public bool? OffersAtStudentHome { get; set; }
    public bool? OffersAtTutorHome { get; set; }
    public bool? OffersOnline { get; set; }
    public bool? OffersNeutralPlace { get; set; }
    public string? TutorHomeAddressHint { get; set; }
    public List<TutorZoneDto>? InterventionZones { get; set; }

    public decimal? HourlyRateXaf { get; set; }
    public bool? TrialSessionEnabled { get; set; }
    public decimal? TrialSessionPriceXaf { get; set; }
    public List<TutorPackageDto>? Packages { get; set; }

    /// <summary>Grille tarifaire (lot 9.1) : chaque liste fournie remplace entièrement la précédente.</summary>
    public List<TutorRateDto>? Rates { get; set; }
    public List<TutorRateModifierDto>? RateModifiers { get; set; }
    public List<TutorDurationDiscountDto>? DurationDiscounts { get; set; }

    /// <summary>
    /// Lot 9.3 : réglages de groupe, pris en compte seulement si
    /// <see cref="UpdateGroupPricing"/> est vrai (enregistrer une autre étape
    /// ne touche pas aux groupes). Méthode vide ou "none" = groupes désactivés.
    /// </summary>
    public bool? UpdateGroupPricing { get; set; }
    public string? GroupPricingMethod { get; set; }
    public int? MaxGroupSize { get; set; }
    public int? GroupFlatPricePercent { get; set; }
    public List<TutorGroupDiscountDto>? GroupDiscounts { get; set; }

    public int? NoticeHours { get; set; }
    public int? MaxSessionsPerWeek { get; set; }
    public List<TutorAvailabilitySlotDto>? AvailabilitySlots { get; set; }

    public int? FullRefundHours { get; set; }
    public int? PartialRefundPercent { get; set; }
    public int? NoRefundHours { get; set; }

    /// <summary>Lot 9.4 : active ou coupe l'offre d'engagement mensuel (null = inchangé).</summary>
    public bool? MonthlyEnabled { get; set; }
    /// <summary>Lot 9.4 : remise mensuelle, 0 à 30 % (refusée au-delà ; null = inchangée).</summary>
    public int? MonthlyDiscountPercent { get; set; }

    /// <summary>Étape atteinte (1-5), pour reprendre l'onboarding où l'utilisateur s'était arrêté.</summary>
    public int? OnboardingStep { get; set; }
}

/// <summary>
/// Corps dédié à la grille de disponibilités (US-PRO-08) : sauvegarde
/// instantanée à chaque toggle de créneau, indépendante du reste du profil
/// (pas de bouton "Enregistrer" séparé côté front).
/// </summary>
public class UpdateTutorAvailabilityRequestDto
{
    public List<TutorAvailabilitySlotDto> Slots { get; set; } = new();
}

public class UploadTutorVerificationDocumentRequestDto
{
    public string DocumentUrl { get; set; } = null!;
}

public class TutorProfileCompletionDto
{
    public int Score { get; set; }
    public List<TutorProfileMissingItemDto> MissingItems { get; set; } = new();
    /// <summary>Codes (field) du minimum exigé pour activer le profil et rester dans la recherche : photo, subjects,
    /// levels, interventionMode, hourlyRate. Clé à part : les éléments manquants restent des paires de chaînes
    /// {field, label}, que les versions du mobile antérieures à 837a2ca lisent en Map&lt;String, String&gt;.</summary>
    public List<string> RequiredFields { get; set; } = new();
}

public class TutorProfileMissingItemDto
{
    /// <summary>Code stable de l'élément (photo, subjects, levels, interventionMode, hourlyRate, availability,
    /// bio, title, video) : les clients traduisent à partir de lui ; Label n'est qu'un repli en français.</summary>
    public string Field { get; set; } = null!;
    public string Label { get; set; } = null!;
}

/// <summary>
/// État léger du mode Répétiteur, sans jamais créer de profil (contrairement à
/// GetOrCreateAsync)  sert à un rappel discret sur le dashboard Professeur
/// qui ne doit apparaître que si le prof a déjà commencé l'onboarding de son
/// plein gré (US-PRO-05 : activation opt-in depuis les paramètres).
/// </summary>
public class TutorOnboardingStatusDto
{
    public bool Started { get; set; }
    public int OnboardingStep { get; set; }
    public int CompletionScore { get; set; }
    public bool IsActive { get; set; }
    /// <summary>Profil en pause : il n'apparaît plus dans le catalogue des répétiteurs.</summary>
    public bool IsOnVacation { get; set; }
    public List<TutorProfileMissingItemDto> MissingItems { get; set; } = new();
    /// <summary>Voir TutorProfileCompletionDto.RequiredFields.</summary>
    public List<string> RequiredFields { get; set; } = new();
}

/// <summary>Résultat d'une recherche de répétiteur côté élève (Module B du référentiel).</summary>
public class TutorSearchResultDto
{
    public int UserId { get; set; }
    /// <summary>Identifiant public du profil tuteur (plan UUID, lot 3a) : accepté par la fiche, le calendrier et les avis.</summary>
    public Guid PublicId { get; set; }
    /// <summary>Libellé de l'adresse /tuteurs/&lt;slug&gt;-&lt;publicId&gt; (plan UUID, lot 3a) : tiré du nom affiché, pour la lecture seulement ; seul publicId identifie le tuteur.</summary>
    public string Slug { get; set; } = "tuteur";
    public string? FullName { get; set; }
    public string? AvatarUrl { get; set; }
    public string? Title { get; set; }
    public decimal? HourlyRateXaf { get; set; }
    /// <summary>Plus bas tarif de base de la grille (lot 9.1), « à partir de ».</summary>
    public decimal? FromHourlyRateXaf { get; set; }
    /// <summary>« À partir de » en présentiel (prix en ligne / 0,7).</summary>
    public decimal? FromInPersonHourlyRateXaf { get; set; }
    public bool IsDiplomaVerified { get; set; }
    /// <summary>Lot 9.5 : vérifié pour le présentiel et non suspendu.</summary>
    public bool IsInPersonVerified { get; set; }
    /// <summary>Lot 9.5 : propose réellement au moins un mode présentiel (vérifié, non suspendu).</summary>
    public bool OffersInPerson { get; set; }
    public bool OffersOnline { get; set; }
    /// <summary>Lot 9.5 : institutions qui cautionnent le tuteur.</summary>
    public List<string> EndorsedByInstitutions { get; set; } = new();
    public double? AverageRating { get; set; }
    public int ReviewCount { get; set; }
    public List<string> Subjects { get; set; } = new();
    public List<string> Levels { get; set; } = new();
    /// <summary>Premier créneau réservable dans les 14 prochains jours (null si aucun).</summary>
    public DateTime? NextAvailableSlot { get; set; }
    /// <summary>Sujets de séance recherchés (17.5) que ce répétiteur couvre ; vide si aucun sujet saisi.</summary>
    public List<string> MatchedTopics { get; set; } = new();
}
