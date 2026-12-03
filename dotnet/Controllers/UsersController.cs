using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.EntityFrameworkCore;
using Backend.Data;
using Backend.Services;
using Backend.Models.Entities;
using Backend.Models.DTOs;
using Backend.Extensions;
using Backend.Utils;

namespace Backend.Controllers;

[ApiController]
[Route("api/users")]
public class UsersController : ControllerBase
{
    private readonly IUserService _userService;
    private readonly IFileUploadService _fileUploadService;
    private readonly ISettingsService _settingsService;
    private readonly ISessionService _sessionService;
    private readonly ITwoFactorService _twoFactorService;
    private readonly IEmailService _emailService;
    private readonly Microsoft.Extensions.Caching.Memory.IMemoryCache _cache;
    private readonly ApplicationDbContext _db;
    private readonly IUserDataExportService _dataExportService;
    private readonly ILogger<UsersController> _logger;

    public UsersController(
        IUserService userService,
        IFileUploadService fileUploadService,
        ISettingsService settingsService,
        ISessionService sessionService,
        ITwoFactorService twoFactorService,
        IEmailService emailService,
        Microsoft.Extensions.Caching.Memory.IMemoryCache cache,
        ApplicationDbContext db,
        IUserDataExportService dataExportService,
        ILogger<UsersController> logger)
    {
        _userService = userService;
        _fileUploadService = fileUploadService;
        _settingsService = settingsService;
        _sessionService = sessionService;
        _twoFactorService = twoFactorService;
        _emailService = emailService;
        _cache = cache;
        _db = db;
        _dataExportService = dataExportService;
        _logger = logger;
    }

    /// <summary>
    /// GET /api/users/me  alias de /api/users/profile.
    ///
    /// Le frontend (AuthContext.initializeAuth) appelle /api/users/me. Sans cette
    /// route, la requête tombait sur le gabarit {id} de DELETE avec id="me" et
    /// renvoyait 405 Method Not Allowed, ce qui empêchait la restauration de la
    /// session : l'utilisateur restait connecté avec un profil vide.
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    public Task<IActionResult> GetMe() => GetProfile();

    [HttpGet("profile")]
    [Authorize]
    public async Task<IActionResult> GetProfile()
    {
        try
        {
            var userId = User.GetUserId();
            var user = await _userService.GetUserByIdAsync(userId);
            if (user == null) return NotFound();

            return Ok(new ProfileResponse
            {
                Id = user.Id,
                PublicId = user.PublicId,
                Email = user.Email,
                FirstName = user.FirstName,
                LastName = user.LastName,
                Username = user.Username,
                Phone = user.Phone,
                Bio = user.Bio,
                Level = user.Level,
                City = user.City,
                Locale = user.Locale,
                Specialization = user.Specialization,
                TargetExam = user.TargetExam,
                TeachingSubjects = user.TeachingSubjects,
                TeachingLevels = user.TeachingLevels,
                ParentChildObjective = user.ParentChildObjective,
                ParentFollowUpPreference = user.ParentFollowUpPreference,
                DateOfBirth = user.DateOfBirth,
                AvatarUrl = user.AvatarUrl,
                CoverUrl = user.CoverUrl,
                Role = Backend.Extensions.SuperAdmin.TokenRole(user.Role), // superadmin vu comme admin par le site
                IsEmailVerified = user.IsEmailVerified,
                CreatedAt = user.CreatedAt
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting profile");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>GET /api/users/me/downloads  historique des téléchargements de l'utilisateur connecté.</summary>
    [HttpGet("me/downloads")]
    [Authorize]
    public async Task<IActionResult> GetMyDownloads([FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        try
        {
            var userId = User.GetUserId();
            if (pageSize > 100) pageSize = 100;

            var downloads = await _db.DownloadHistories
                .AsNoTracking()
                .Where(d => d.UserId == userId)
                .Include(d => d.Subject)
                .OrderByDescending(d => d.CreatedAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(d => new
                {
                    id = d.Id,
                    subjectId = d.SubjectId,
                    title = d.Subject != null ? d.Subject.Title : d.FileName ?? "Téléchargement",
                    fileName = d.FileName,
                    downloadedAt = d.CreatedAt,
                })
                .ToListAsync();

            return Ok(downloads);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting download history");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpPut("profile")]
    [Authorize]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateProfileRequest request)
    {
        if (ContentModeration.Check(request.Bio) is { } refus) return ContentModeration.ToResult(refus);
        try
        {
            var userId = User.GetUserId();
            var user = await _userService.GetUserByIdAsync(userId);
            if (user == null) return NotFound();

            if (request.FirstName != null) user.FirstName = request.FirstName;
            if (request.LastName != null) user.LastName = request.LastName;
            if (request.Username != null)
            {
                var candidate = request.Username.Trim();
                if (candidate.Length == 0)
                {
                    user.Username = null; // Vider le champ est permis explicitement.
                }
                else if (candidate == user.Username)
                {
                    // Inchangé : le profil renvoie le nom d'utilisateur à chaque enregistrement ; un ancien nom
                    // (format « prénom.nom ») ne doit pas bloquer l'enregistrement des autres champs.
                }
                else
                {
                    // Le point est permis : les comptes créés avant novembre 2026 ont un nom « prénom.nom ».
                    if (candidate.Length < 3 || candidate.Length > 32 || !System.Text.RegularExpressions.Regex.IsMatch(candidate, "^[a-zA-Z0-9._-]+$"))
                        return BadRequest(new { error = "Le nom d'utilisateur doit faire 3 à 32 caractères (lettres, chiffres, point, - ou _)." });

                    var taken = await _db.Users.AnyAsync(u => u.Id != userId && u.Username == candidate);
                    if (taken)
                        return BadRequest(new { error = "Ce nom d'utilisateur est déjà pris." });

                    user.Username = candidate;
                }
            }
            if (request.Phone != null) user.Phone = request.Phone;
            if (request.Bio != null) user.Bio = request.Bio;
            // Une valeur vide n'efface pas la classe : seul un nouveau choix la remplace.
            var newLevel = !string.IsNullOrWhiteSpace(request.Level) ? request.Level : request.CurrentLevel;
            if (!string.IsNullOrWhiteSpace(newLevel)) user.Level = SchoolLabels.Normalize(newLevel);
            if (request.City != null) user.City = request.City;
            // Lot 10.6 : "EN", "en-GB"... sont acceptés et ramenés à "en" ou "fr".
            if (!string.IsNullOrWhiteSpace(request.Locale) && request.Locale.Trim().ToLowerInvariant().Split('-', '_')[0] is "fr" or "en")
                user.Locale = Backend.Services.AiLocaleHeaderHandler.Normalize(request.Locale);
            if (request.Specialization != null) user.Specialization = request.Specialization;
            if (request.TargetExam != null) user.TargetExam = SchoolLabels.Normalize(request.TargetExam);
            if (request.TeachingSubjects != null) user.TeachingSubjects = request.TeachingSubjects;
            if (request.TeachingLevels != null) user.TeachingLevels = request.TeachingLevels;
            if (request.ParentChildObjective != null) user.ParentChildObjective = request.ParentChildObjective;
            if (request.ParentFollowUpPreference is "close" or "weekly" or "minimal") user.ParentFollowUpPreference = request.ParentFollowUpPreference;
            // Décision 15.3 : jamais de date dans le futur (pas de contrôle d'âge
            // minimum ici  seule la conformité RGPD de l'export est concernée).
            if (request.DateOfBirth.HasValue && request.DateOfBirth.Value.Date <= DateTime.UtcNow.Date)
                user.DateOfBirth = request.DateOfBirth.Value.Date;

            var updated = await _userService.UpdateUserAsync(user);

            if (request.LearningStyle != null)
            {
                var ctx = await _db.ChatbotContexts.FirstOrDefaultAsync(c => c.UserId == userId);
                if (ctx == null)
                {
                    ctx = new ChatbotContext { UserId = userId, LearningStyle = request.LearningStyle, UpdatedAt = DateTime.UtcNow };
                    _db.ChatbotContexts.Add(ctx);
                }
                else
                {
                    ctx.LearningStyle = request.LearningStyle;
                    ctx.UpdatedAt = DateTime.UtcNow;
                }
                await _db.SaveChangesAsync();
            }

            return Ok(new ProfileResponse
            {
                Id = updated.Id,
                Email = updated.Email,
                FirstName = updated.FirstName,
                LastName = updated.LastName,
                Username = updated.Username,
                Phone = updated.Phone,
                Bio = updated.Bio,
                Level = updated.Level,
                City = updated.City,
                Locale = updated.Locale,
                Specialization = updated.Specialization,
                TargetExam = updated.TargetExam,
                TeachingSubjects = updated.TeachingSubjects,
                TeachingLevels = updated.TeachingLevels,
                ParentChildObjective = updated.ParentChildObjective,
                ParentFollowUpPreference = updated.ParentFollowUpPreference,
                DateOfBirth = updated.DateOfBirth,
                AvatarUrl = updated.AvatarUrl,
                CoverUrl = updated.CoverUrl,
                Role = updated.Role,
                IsEmailVerified = updated.IsEmailVerified,
                CreatedAt = updated.CreatedAt
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating profile");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// GET /api/users/profile/completion  Module 15 (lot 6) : généralise à
    /// l'élève, au professeur (catalogue) et au parent le score de
    /// complétude 0-100 + liste d'éléments manquants déjà en place pour le
    /// mode Répétiteur (TutorProfileService.ComputeCompletion). Un seul
    /// endpoint paramétré par le rôle réel de l'appelant plutôt qu'un par
    /// rôle : la forme de la réponse (score + liste) est strictement
    /// identique pour les trois, seule la composition des items change.
    /// </summary>
    [HttpGet("profile/completion")]
    [Authorize]
    public async Task<IActionResult> GetProfileCompletion()
    {
        try
        {
            var userId = User.GetUserId();
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null) return NotFound();

            var missing = new List<ProfileMissingItemDto>();
            var score = 100;
            void Check(bool present, int weight, string field, string label)
            {
                if (!present)
                {
                    score -= weight;
                    missing.Add(new ProfileMissingItemDto { Field = field, Label = label });
                }
            }

            switch (user.Role)
            {
                case "student":
                    var learningStyle = await _db.ChatbotContexts.AsNoTracking()
                        .Where(c => c.UserId == userId).Select(c => c.LearningStyle).FirstOrDefaultAsync();
                    var hasEnrollment = await _db.Enrollments.AsNoTracking()
                        .AnyAsync(e => e.UserId == userId && !e.IsDeleted);
                    Check(!string.IsNullOrWhiteSpace(user.Level), 20, "level", "Niveau");
                    // Primaire, collège, Form 1 à 5 : pas de série ni de filière à déclarer.
                    Check(!SchoolLabels.NeedsSpecialization(user.Level) || !string.IsNullOrWhiteSpace(user.Specialization), 15, "specialization", "Filière / série");
                    Check(!string.IsNullOrWhiteSpace(user.TargetExam), 15, "targetExam", "Examen ou concours visé");
                    Check(!string.IsNullOrWhiteSpace(learningStyle), 15, "learningStyle", "Style d'apprentissage");
                    Check(hasEnrollment, 20, "enrollment", "Au moins une matière suivie");
                    Check(!string.IsNullOrWhiteSpace(user.AvatarUrl), 5, "avatar", "Photo de profil");
                    Check(!string.IsNullOrWhiteSpace(user.Phone), 10, "phone", "Numéro de téléphone");
                    break;

                case "teacher":
                    Check(user.TeachingSubjects.Count > 0, 25, "teachingSubjects", "Matières enseignées");
                    Check(user.TeachingLevels.Count > 0, 20, "teachingLevels", "Niveaux enseignés");
                    Check(!string.IsNullOrWhiteSpace(user.Bio), 15, "bio", "Bio courte");
                    Check(!string.IsNullOrWhiteSpace(user.AvatarUrl), 15, "avatar", "Photo de profil");
                    Check(!string.IsNullOrWhiteSpace(user.Phone), 15, "phone", "Numéro de téléphone");
                    Check(!string.IsNullOrWhiteSpace(user.City), 10, "city", "Ville");
                    break;

                case "parent":
                    var hasChild = await _db.ParentStudentLinks.AsNoTracking()
                        .AnyAsync(l => l.ParentId == userId && l.Status == "accepted");
                    Check(hasChild, 30, "children", "Au moins un enfant lié");
                    Check(!string.IsNullOrWhiteSpace(user.ParentChildObjective), 20, "childObjective", "Objectif déclaré pour l'enfant");
                    Check(!string.IsNullOrWhiteSpace(user.ParentFollowUpPreference), 15, "followUpPreference", "Préférence de suivi");
                    Check(!string.IsNullOrWhiteSpace(user.Phone), 20, "phone", "Numéro de téléphone");
                    Check(!string.IsNullOrWhiteSpace(user.AvatarUrl), 15, "avatar", "Photo de profil");
                    break;

                case "institution":
                    var inst = user.InstitutionId == null ? null : await _db.Institutions.AsNoTracking()
                        .FirstOrDefaultAsync(i => i.Id == user.InstitutionId && !i.IsDeleted);
                    Check(inst != null, 30, "institution", "Fiche de l'établissement");
                    Check(!string.IsNullOrWhiteSpace(inst?.City), 15, "city", "Ville");
                    Check(!string.IsNullOrWhiteSpace(inst?.Phone ?? user.Phone), 15, "phone", "Numéro de téléphone");
                    Check(!string.IsNullOrWhiteSpace(inst?.Type), 10, "institutionType", "Type d'établissement");
                    Check(!string.IsNullOrWhiteSpace(inst?.Cycles), 10, "cycles", "Cycles enseignés");
                    Check(!string.IsNullOrWhiteSpace(inst?.Subsystem), 10, "subsystem", "Sous-système");
                    Check(!string.IsNullOrWhiteSpace(user.AvatarUrl), 10, "logo", "Logo");
                    break;

                default:
                    // Rôle sans profil applicatif dédié (admin) :
                    // réponse propre plutôt qu'une erreur, comme l'exige le
                    // cas limite du Module 15.
                    return Ok(new ProfileCompletionDto { Score = 100, MissingItems = new() });
            }

            return Ok(new ProfileCompletionDto { Score = Math.Max(0, score), MissingItems = missing });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error computing profile completion");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpPost("profile/avatar")]
    [Authorize]
    public async Task<IActionResult> UploadAvatar([FromForm] IFormFile file)
    {
        try
        {
            var userId = User.GetUserId();

            if (file == null || file.Length == 0)
                return BadRequest(new { error = "No file provided" });

            if (!_fileUploadService.IsValidImageFile(file))
                return BadRequest(new { error = "Invalid image file. Allowed: JPG, PNG, GIF, WEBP. Max size: 5MB" });

            var user = await _userService.GetUserByIdAsync(userId);
            if (user == null) return NotFound();

            if (!string.IsNullOrEmpty(user.AvatarUrl))
                await _fileUploadService.DeleteAvatarAsync(user.AvatarUrl);

            var avatarUrl = await _fileUploadService.UploadAvatarAsync(userId, file);
            user.AvatarUrl = avatarUrl;
            await _userService.UpdateUserAsync(user);

            return Ok(new { avatarUrl });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error uploading avatar");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // Legacy route  redirect to /api/users/profile/avatar
    [HttpPost("avatar")]
    [Authorize]
    public IActionResult UploadAvatarLegacy()
        => RedirectPermanentPreserveMethod("profile/avatar");

    [HttpDelete("avatar")]
    [Authorize]
    public async Task<IActionResult> DeleteAvatar()
    {
        try
        {
            var userId = User.GetUserId();
            var user = await _userService.GetUserByIdAsync(userId);

            if (user == null || string.IsNullOrEmpty(user.AvatarUrl))
                return NotFound(new { error = "No avatar to delete" });

            await _fileUploadService.DeleteAvatarAsync(user.AvatarUrl);
            user.AvatarUrl = null;
            await _userService.UpdateUserAsync(user);

            return Ok(new { success = true, message = "Avatar deleted successfully" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting avatar");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpGet("profile/statistics")]
    [Authorize]
    public async Task<IActionResult> GetProfileStatistics()
    {
        try
        {
            var userId = User.GetUserId();
            var today = DateTime.UtcNow.Date;
            var weekAgo = today.AddDays(-7);

            var totalCoursesEnrolled = await _db.Enrollments
                .CountAsync(e => e.UserId == userId);

            var completedCourses = await _db.Enrollments
                .CountAsync(e => e.UserId == userId && e.IsCompleted);

            // Score moyen : QuizAttempts est la vraie source d'activité de quiz
            // (0-100, ramené sur 20 pour l'affichage "X / 20"). L'ancien calcul
            // lisait LearningHistories.QuizScore, un champ presque toujours vide
            // (alimenté uniquement par le flux ExamCoach) : la carte "Score
            // moyen" affichait 0 même pour un élève actif en quiz.
            var attempts = await _db.QuizAttempts
                .AsNoTracking()
                .Where(a => a.UserId == userId && a.IsCompleted)
                .Select(a => new { a.Score, a.CompletedAt })
                .ToListAsync();

            var avgScore100 = attempts.Count == 0 ? 0.0 : (double)attempts.Average(a => a.Score);
            var averageScore = Math.Round(avgScore100 / 5.0, 1);
            var quizCompleted = attempts.Count;

            var recentAttempts = attempts.Where(a => a.CompletedAt >= weekAgo).ToList();
            var priorAttempts  = attempts.Where(a => a.CompletedAt < weekAgo && a.CompletedAt >= weekAgo.AddDays(-7)).ToList();
            int? scoreDelta = recentAttempts.Count > 0 && priorAttempts.Count > 0
                ? (int)Math.Round((double)(recentAttempts.Average(a => a.Score) - priorAttempts.Average(a => a.Score)) / 5.0)
                : null;

            var sixMonthsAgo = new DateTime(today.Year, today.Month, 1).AddMonths(-5);
            var scoredForMonths = attempts.Where(a => a.CompletedAt >= sixMonthsAgo).ToList();
            var monthlyScores = Enumerable.Range(0, 6).Select(offset =>
            {
                var monthStart = new DateTime(today.Year, today.Month, 1).AddMonths(-5 + offset);
                var monthEnd = monthStart.AddMonths(1);
                var slice = scoredForMonths.Where(a => a.CompletedAt >= monthStart && a.CompletedAt < monthEnd).ToList();
                return slice.Count == 0 ? 0.0 : Math.Round((double)slice.Average(a => a.Score) / 5.0, 1);
            }).ToList();

            // Temps d'étude : combine toutes les activités qui représentent du
            // temps réel passé à étudier, chacune datée par le jour où elle a
            // eu lieu (pour le total ET la répartition par jour) :
            //   - StudySessions      : sessions guidées + consultations de PDF
            //                          (voir StudySessionComplete/LogStudyTime)
            //   - QuizAttempts       : TimeSpentSeconds, déjà enregistré par quiz
            //   - RevisionEnrollments: durée réelle (CompletedAt - StartedAt),
            //                          ou à défaut la durée estimée de la fiche
            var studyEvents = new List<(DateTime Day, int Minutes)>();

            var sessions = await _db.StudySessions
                .Where(s => s.UserId == userId)
                .Select(s => new { s.CreatedAt, s.Duration })
                .ToListAsync();
            studyEvents.AddRange(sessions.Select(s => (s.CreatedAt.Date, s.Duration)));

            var quizTimes = await _db.QuizAttempts
                .Where(a => a.UserId == userId && a.TimeSpentSeconds != null && a.TimeSpentSeconds > 0)
                .Select(a => new { a.CompletedAt, a.TimeSpentSeconds })
                .ToListAsync();
            studyEvents.AddRange(quizTimes.Select(a => (a.CompletedAt.Date, (a.TimeSpentSeconds!.Value + 59) / 60)));

            var revisionTimes = await _db.RevisionEnrollments
                .Where(r => r.UserId == userId && r.CompletedAt != null)
                .Select(r => new { r.StartedAt, r.CompletedAt, RevisionMinutes = r.Revision != null ? r.Revision.DurationMinutes : null })
                .ToListAsync();
            studyEvents.AddRange(revisionTimes.Select(r =>
            {
                var minutes = r.StartedAt != null
                    ? Math.Max(1, (int)Math.Round((r.CompletedAt!.Value - r.StartedAt.Value).TotalMinutes))
                    : (r.RevisionMinutes ?? 0);
                return (r.CompletedAt!.Value.Date, minutes);
            }).Where(e => e.Item2 > 0));

            var totalStudyMinutes = studyEvents.Sum(e => e.Minutes);
            var totalTimeSeconds = totalStudyMinutes * 60;

            var weeklyStudyHours = Enumerable.Range(0, 7).Select(offset =>
            {
                var day = today.AddDays(-6 + offset);
                var mins = studyEvents.Where(e => e.Day == day).Sum(e => e.Minutes);
                return Math.Round(mins / 60.0, 1);
            }).ToList();

            // Téléchargements
            var totalDownloads = await _db.DownloadHistories.CountAsync(d => d.UserId == userId);
            var weeklyDownloads = await _db.DownloadHistories.CountAsync(d => d.UserId == userId && d.CreatedAt >= weekAgo);
            var weekDownloadDates = await _db.DownloadHistories
                .Where(d => d.UserId == userId && d.CreatedAt >= today.AddDays(-6))
                .Select(d => d.CreatedAt.Date)
                .ToListAsync();
            var weeklyDownloadTrend = Enumerable.Range(0, 7)
                .Select(offset => weekDownloadDates.Count(d => d == today.AddDays(-6 + offset)))
                .ToList();

            // Série de jours actifs : quiz, session d'étude ou téléchargement
            // comptent tous comme un jour "étudié", sur une fenêtre de 180 jours.
            var sinceStreak = today.AddDays(-180);
            var activeDates = new HashSet<DateTime>();
            foreach (var d in attempts.Where(a => a.CompletedAt >= sinceStreak).Select(a => a.CompletedAt.Date)) activeDates.Add(d);
            foreach (var d in await _db.StudySessions.Where(s => s.UserId == userId && s.CreatedAt >= sinceStreak).Select(s => s.CreatedAt.Date).ToListAsync()) activeDates.Add(d);
            foreach (var d in await _db.DownloadHistories.Where(x => x.UserId == userId && x.CreatedAt >= sinceStreak).Select(x => x.CreatedAt.Date).ToListAsync()) activeDates.Add(d);
            foreach (var d in revisionTimes.Where(r => r.CompletedAt >= sinceStreak).Select(r => r.CompletedAt!.Value.Date)) activeDates.Add(d);

            var currentStreak = 0;
            var cursor = activeDates.Contains(today) ? today : today.AddDays(-1);
            while (activeDates.Contains(cursor)) { currentStreak++; cursor = cursor.AddDays(-1); }

            var longestStreak = 0;
            var run = 0;
            for (var d = sinceStreak; d <= today; d = d.AddDays(1))
            {
                if (activeDates.Contains(d)) { run++; longestStreak = Math.Max(longestStreak, run); }
                else run = 0;
            }

            var streakTrend = Enumerable.Range(0, 7)
                .Select(offset => activeDates.Contains(today.AddDays(-6 + offset)) ? 1 : 0)
                .ToList();

            static string FormatStudyTime(int minutes)
            {
                if (minutes <= 0) return "0 min";
                var h = minutes / 60;
                var m = minutes % 60;
                if (h <= 0) return $"{m} min";
                return m > 0 ? $"{h} h {m:D2}" : $"{h} h";
            }

            return Ok(new ProfileStatisticsResponse
            {
                TotalCoursesEnrolled = totalCoursesEnrolled,
                CompletedCourses = completedCourses,
                AverageScore = averageScore,
                TotalTimeSeconds = totalTimeSeconds,
                QuizCompleted = quizCompleted,
                ScoreDelta = scoreDelta,
                TotalDownloads = totalDownloads,
                WeeklyDownloads = weeklyDownloads,
                WeeklyDownloadTrend = weeklyDownloadTrend,
                StudyTimeFormatted = FormatStudyTime(totalStudyMinutes),
                StudyGoal = null,
                CurrentStreak = currentStreak,
                LongestStreak = longestStreak,
                StreakTrend = streakTrend,
                WeeklyStudyHours = weeklyStudyHours,
                MonthlyScores = monthlyScores,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting profile statistics");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpGet("profile/subscriptions")]
    [Authorize]
    public async Task<IActionResult> GetProfileSubscriptions()
    {
        try
        {
            var userId = User.GetUserId();

            var subs = await _db.Subscriptions
                .Where(s => s.UserId == userId && !s.IsDeleted)
                .Include(s => s.PricingPlan)
                .OrderByDescending(s => s.StartDate)
                .Select(s => new ProfileSubscriptionDto
                {
                    Id = s.Id,
                    PlanName = s.PricingPlan != null ? s.PricingPlan.Name : null,
                    Price = s.PricingPlan != null ? s.PricingPlan.Price : 0,
                    StartDate = s.StartDate,
                    EndDate = s.EndDate,
                    Status = s.Status,
                    RenewalCount = s.RenewalCount
                })
                .ToListAsync();

            return Ok(subs);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting profile subscriptions");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // Lot 9.7a (18.9) : GET /api/users (administration) retirée : pur doublon,
    // moins complet, de GET /api/admin/users (filtres, présence, paiement).

    /// <summary>
    /// Suppression de son propre compte (page Profil → Zone de danger).
    /// Le front appelait DELETE /api/users/me, qui n'existait pas : la
    /// suppression échouait systématiquement. Suppression douce, comme
    /// celle de l'administration (compte désactivé, données conservées
    /// le temps du délai de rétractation).
    /// </summary>
    [HttpDelete("me")]
    [Authorize]
    public async Task<IActionResult> DeleteMe()
    {
        try
        {
            var userId = User.GetUserId();
            var result = await _userService.SoftDeleteUserAsync(userId, userId);
            if (!result) return NotFound(new { error = "Compte introuvable." });
            // Atelier WinAI : documents personnels retirés du stockage et du RAG (au mieux : n'empêche jamais
            // la suppression du compte ; une source restante est aussi supprimée en cascade avec l'utilisateur).
            try
            {
                var bearer = Request.Headers["Authorization"].ToString();
                await HttpContext.RequestServices.GetRequiredService<Backend.Services.WinAi.IWinAiSourceService>()
                    .PurgeUserAsync(userId, string.IsNullOrEmpty(bearer) ? null : bearer, HttpContext.RequestAborted);
            }
            catch (Exception ex) { _logger.LogWarning(ex, "Sources WinAI non purgées pour l'utilisateur {UserId}", userId); }
            return Ok(new { success = true, message = "Votre compte a été supprimé." });
        }
        catch (WalletHolderDeletionBlockedException ex)
        {
            // Suivi 17.14 : titulaire du portefeuille d'une institution.
            return Conflict(new { success = false, code = "wallet_holder", error = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error self-deleting user");
            return StatusCode(500, new { error = "La suppression du compte a échoué. Réessayez plus tard." });
        }
    }

    // Lot 9.7a (18.1, 18.9) : DELETE /api/users/{id}, POST {id}/restore et
    // DELETE {id}/permanent retirées : doublons des actions de
    // /api/admin/users (DELETE {id}, POST {id}/reactivate, DELETE {id}/hard),
    // qui seules exigent un motif, protègent le dernier administrateur,
    // révoquent les sessions, invalident le cache d'état et écrivent au
    // journal d'audit. Aucun appelant (web, mobile, tests).

    [HttpGet("{id:entityref}/statistics")]
    [Authorize]
    public async Task<IActionResult> GetUserStatistics([FromRoute(Name = "id")] string idRef)
    {
        // Plan UUID : l'entier ou l'identifiant public est accepté (double forme, voir Utils/EntityRef.cs).
        if (!EntityRef.TryParse(idRef, out var reference)
            || await _db.Users.IgnoreQueryFilters().ResolveIdAsync(reference) is not { } id)
            return NotFound();
        try
        {
            var currentUserId = User.GetUserId();
            if (currentUserId != id && !User.IsAdmin())
                return Forbid();

            var statistics = await _userService.GetUserStatisticsAsync(id);
            return Ok(statistics);
        }
        catch (InvalidOperationException ex) when (ex.Message.EndsWith("not found", StringComparison.OrdinalIgnoreCase))
        {
            // Utilisateur inexistant (l'administrateur peut interroger n'importe quel identifiant) : 404, pas 500.
            return NotFound(new { error = "Utilisateur introuvable." });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting statistics for user {UserId}", id);
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Nombre de codes erronés tolérés avant d'exiger un nouvel envoi
    /// (Module 20). Le compteur vit en mémoire plutôt qu'en base : aucune
    /// colonne n'existe pour le porter, et le projet présente déjà une dérive
    /// connue entre le modèle déclaré et le schéma déployé qu'une nouvelle
    /// migration aggraverait. Conséquence assumée : le compteur repart à zéro
    /// au redémarrage du service et n'est pas partagé entre instances.
    /// </summary>
    private const int MaxEmailChangeAttempts = 5;

    private static string EmailChangeAttemptsKey(int userId) => $"email-change-attempts:{userId}";

    /// <summary>
    /// Code numérique à 6 chiffres tiré d'une source cryptographique, sans
    /// biais modulo.
    /// </summary>
    private static string GenerateSecureNumericCode() =>
        System.Security.Cryptography.RandomNumberGenerator
            .GetInt32(0, 1_000_000)
            .ToString("D6");

    [HttpPost("change-email")]
    [Authorize]
    public async Task<IActionResult> ChangeEmail([FromBody] ChangeEmailRequest request)
    {
        try
        {
            var userId = User.GetUserId();
            var user = await _userService.GetUserByIdAsync(userId);
            if (user == null) return NotFound(new { error = "User not found" });

            // Confirmation par le mot de passe actuel. Un compte créé avec Google n'a pas de mot de passe :
            // la session suffit.
            if (!string.IsNullOrEmpty(user.PasswordHash))
            {
                if (string.IsNullOrEmpty(request.Password))
                    return BadRequest(new { success = false, code = "mot_de_passe_requis", error = "Saisissez votre mot de passe actuel pour changer d'adresse e-mail.", message = "Saisissez votre mot de passe actuel pour changer d'adresse e-mail." });
                bool ok;
                try { ok = BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash); }
                catch (BCrypt.Net.SaltParseException) { ok = false; }
                if (!ok)
                    return BadRequest(new { success = false, code = "mot_de_passe_incorrect", error = "Mot de passe incorrect.", message = "Mot de passe incorrect." });
            }

            var existing = await _userService.GetUserByEmailAsync(request.NewEmail);
            if (existing != null && existing.Id != userId)
                return BadRequest(new { error = "Email already in use" });

            // Module 20 : le jeton généré ici était un GUID de 36 caractères,
            // que le corps de confirmation n'accepte pas (code de 6 à 10
            // caractères), et qui n'était de toute façon envoyé à personne.
            // On génère un vrai code numérique, cryptographiquement aléatoire
            // (le reste du projet utilise System.Random, non cryptographique),
            // et on l'envoie réellement à l'adresse cible : sans cet envoi, la
            // vérification du code rendrait la fonctionnalité inutilisable.
            var code = GenerateSecureNumericCode();

            user.PendingEmail = request.NewEmail;
            user.EmailChangeToken = code;
            user.EmailChangeTokenExpiry = DateTime.UtcNow.AddMinutes(15);
            await _userService.UpdateUserAsync(user);

            // Les tentatives précédentes ne doivent pas peser sur un nouveau code.
            _cache.Remove(EmailChangeAttemptsKey(userId));

            // L'échec d'envoi ne doit pas masquer l'enregistrement du code :
            // l'utilisateur peut redemander un envoi.
            await _emailService.SendEmailChangeVerificationAsync(
                request.NewEmail, user.FirstName ?? "", code);

            return Ok(new { success = true, message = "Verification code sent to new email", newEmail = request.NewEmail, expiresIn = 15 });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error changing email");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpPost("confirm-email-change")]
    [Authorize]
    public async Task<IActionResult> ConfirmEmailChange([FromBody] ConfirmEmailChangeRequest request)
    {
        try
        {
            var userId = User.GetUserId();
            var user = await _userService.GetUserByIdAsync(userId);
            if (user == null) return NotFound(new { error = "User not found" });

            if (string.IsNullOrEmpty(user.PendingEmail))
                return BadRequest(new { error = "No pending email change" });

            if (!user.EmailChangeTokenExpiry.HasValue || user.EmailChangeTokenExpiry < DateTime.UtcNow)
                return BadRequest(new { error = "Verification code expired" });

            // Module 20 : le code reçu n'était jamais lu. Seule l'expiration
            // était testée, si bien que deux appels suffisaient à s'approprier
            // une adresse non possédée, avec l'indicateur « vérifié » posé.
            var attemptsKey = EmailChangeAttemptsKey(userId);
            var attempts = _cache.Get<int?>(attemptsKey) ?? 0;
            if (attempts >= MaxEmailChangeAttempts)
            {
                _logger.LogWarning("Trop de tentatives de confirmation de changement d'adresse pour l'utilisateur {UserId}", userId);
                return StatusCode(429, new { error = "Too many attempts. Request a new code." });
            }

            // Comparaison à temps constant : le code est un secret court, une
            // comparaison de chaîne ordinaire fuit sa longueur commune.
            var expected = user.EmailChangeToken ?? "";
            var provided = request.VerificationCode ?? "";
            var codeMatches = expected.Length > 0 &&
                System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(expected.PadRight(32)[..32]),
                    System.Text.Encoding.UTF8.GetBytes(provided.PadRight(32)[..32]));

            if (!codeMatches)
            {
                // La fenêtre de comptage suit celle du code lui-même.
                _cache.Set(attemptsKey, attempts + 1, TimeSpan.FromMinutes(15));
                return BadRequest(new { error = "Invalid verification code" });
            }

            // L'adresse cible a pu être prise par un autre compte entre la
            // demande et la confirmation : le contrôle initial ne suffit pas.
            var conflicting = await _userService.GetUserByEmailAsync(user.PendingEmail);
            if (conflicting != null && conflicting.Id != userId)
            {
                user.PendingEmail = null;
                user.EmailChangeToken = null;
                user.EmailChangeTokenExpiry = null;
                await _userService.UpdateUserAsync(user);
                return BadRequest(new { error = "Email already in use" });
            }

            _cache.Remove(attemptsKey);

            user.Email = user.PendingEmail;
            user.PendingEmail = null;
            user.EmailChangeToken = null;
            user.EmailChangeTokenExpiry = null;
            user.IsEmailVerified = true;
            await _userService.UpdateUserAsync(user);

            return Ok(new { success = true, message = "Email changed successfully", newEmail = user.Email });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error confirming email change");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    /// <summary>
    /// Module 43 (lot 7)  export RGPD. GET /api/users/me/export exporte
    /// l'utilisateur courant ; ?childId=N exporte à la place un enfant
    /// mineur lié par un lien parent-enfant ACCEPTED (§6.8 du suivi), jamais
    /// un autre tiers. Retourné directement en pièce jointe JSON : pas
    /// d'archive intermédiaire à protéger dans le temps, pas de jeton de
    /// téléchargement à gérer  le fichier n'existe que dans la réponse HTTP,
    /// elle-même protégée par l'authentification de cette route.
    /// </summary>
    [HttpGet("me/export")]
    [Authorize]
    public async Task<IActionResult> ExportMyData([FromQuery] int? childId)
    {
        try
        {
            var requesterId = User.GetUserId();
            var targetUserId = requesterId;
            var exportedForParent = false;

            if (childId.HasValue && childId.Value != requesterId)
            {
                var linkAccepted = await _db.ParentStudentLinks.AsNoTracking()
                    .AnyAsync(l => l.ParentId == requesterId && l.StudentId == childId.Value && l.Status == "accepted");
                if (!linkAccepted)
                    return StatusCode(403, new { error = "Aucun lien parent-enfant accepté avec ce compte : export refusé." });

                targetUserId = childId.Value;
                exportedForParent = true;
            }

            var export = await _dataExportService.BuildExportAsync(targetUserId, exportedForParent);
            var json = System.Text.Json.JsonSerializer.Serialize(export, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles,
            });
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            var fileName = $"winplus-export-{targetUserId}-{DateTime.UtcNow:yyyyMMdd}.json";
            return File(bytes, "application/json", fileName);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(new { error = "Utilisateur introuvable." });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting user data");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpGet("settings/notifications")]
    [Authorize]
    public async Task<IActionResult> GetNotificationSettings()
    {
        try
        {
            var settings = await _settingsService.GetNotificationSettingsAsync(User.GetUserId());
            return Ok(settings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting notification settings");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpPut("settings/notifications")]
    [Authorize]
    public async Task<IActionResult> UpdateNotificationSettings([FromBody] NotificationSettingsDto settings)
    {
        try
        {
            // L'identifiant vient du jeton : celui du corps est ignoré (les clients ne l'envoyaient pas
            // toujours, ce qui donnait un 403).
            var userId = User.GetUserId();
            settings.UserId = userId;

            var updated = await _settingsService.SaveNotificationSettingsAsync(userId, settings);
            return Ok(updated);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating notification settings");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpGet("settings/privacy")]
    [Authorize]
    public async Task<IActionResult> GetPrivacySettings()
    {
        try
        {
            var settings = await _settingsService.GetPrivacySettingsAsync(User.GetUserId());
            return Ok(settings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting privacy settings");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpPut("settings/privacy")]
    [Authorize]
    public async Task<IActionResult> UpdatePrivacySettings([FromBody] PrivacySettingsDto settings)
    {
        try
        {
            var userId = User.GetUserId();
            settings.UserId = userId;

            var updated = await _settingsService.SavePrivacySettingsAsync(userId, settings);
            return Ok(updated);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating privacy settings");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpGet("sessions")]
    [Authorize]
    public async Task<IActionResult> GetSessions()
    {
        try
        {
            var sessions = await _sessionService.GetUserSessionsAsync(User.GetUserId());
            return Ok(sessions);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting sessions");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    [HttpDelete("sessions/{sessionId}")]
    [Authorize]
    public async Task<IActionResult> DeleteSession(int sessionId)
    {
        try
        {
            var userId = User.GetUserId();
            var session = await _sessionService.GetSessionByIdAsync(sessionId);

            if (session == null || (session.UserId != userId && !User.IsAdmin()))
                return NotFound(new { error = "Session not found" });

            await _sessionService.DeleteSessionAsync(sessionId);
            return Ok(new { success = true, message = "Session terminated successfully" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting session");
            return StatusCode(500, new { error = "Internal server error" });
        }
    }

    // ── Double authentification (refaite le 28/11/2026, voir TwoFactorService) ──────────────────────
    // Refus : 400 {success:false, code, error, message}. Codes : deja_active, aucune_activation, code_invalide,
    // code_requis, non_active, mot_de_passe_requis, mot_de_passe_incorrect, secret_illisible.

    private static ObjectResult TwoFactorRefusal(string code, string message, int status = 400) =>
        new(new { success = false, code, error = message, message }) { StatusCode = status };

    [HttpGet("2fa/status")]
    [Authorize]
    public async Task<IActionResult> Get2FAStatus()
        => Ok(await _twoFactorService.GetTwoFactorStatusAsync(User.GetUserId()));

    /// <summary>Étape 1 : nouveau secret en attente, QR code (PNG) et clé à saisir à la main.</summary>
    [HttpPost("2fa/enable")]
    [Authorize]
    public async Task<IActionResult> Enable2FA()
    {
        var userId = User.GetUserId();
        var email = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync();
        try
        {
            return Ok(await _twoFactorService.StartSetupAsync(userId, email ?? $"compte-{userId}"));
        }
        catch (TwoFactorException ex)
        {
            return TwoFactorRefusal(ex.Code, ex.Message, ex.Code == "deja_active" ? 409 : 400);
        }
    }

    /// <summary>Étape 2 : premier code de l'application ; active la double authentification et renvoie les
    /// 8 codes de secours, affichés une seule fois.</summary>
    [HttpPost("2fa/verify")]
    [Authorize]
    public async Task<IActionResult> Verify2FA([FromBody] Verify2FARequestDto request)
    {
        try
        {
            var (status, backupCodes) = await _twoFactorService.ConfirmSetupAsync(User.GetUserId(), request.Code ?? "");
            return Ok(new
            {
                success = true,
                message = "Double authentification activée. Conservez vos codes de secours en lieu sûr : ils ne seront plus affichés.",
                status,
                backupCodes,
            });
        }
        catch (TwoFactorException ex)
        {
            return TwoFactorRefusal(ex.Code, ex.Message, ex.Code == "deja_active" ? 409 : 400);
        }
    }

    /// <summary>Nouveaux codes de secours (les anciens deviennent inutilisables) ; code de l'application exigé.</summary>
    [HttpPost("2fa/backup-codes")]
    [Authorize]
    public async Task<IActionResult> Regenerate2FABackupCodes([FromBody] RegenerateBackupCodesRequestDto request)
    {
        try
        {
            var codes = await _twoFactorService.RegenerateBackupCodesAsync(User.GetUserId(), request.Code ?? "");
            return Ok(new { success = true, backupCodes = codes });
        }
        catch (TwoFactorException ex)
        {
            return TwoFactorRefusal(ex.Code, ex.Message);
        }
    }

    /// <summary>
    /// Méthodes de paiement sauvegardées (Mobile Money / cartes).
    /// WinPlus utilise NotchPay – les tokens sont gérés côté NotchPay,
    /// ces endpoints exposent une liste vide jusqu'à l'intégration complète.
    /// </summary>
    [HttpGet("{userId:int}/payment-methods")]
    [Authorize]
    public IActionResult GetPaymentMethods(int userId)
    {
        var callerId = User.GetUserId();
        if (callerId != userId && !User.IsAdmin()) return Forbid();
        return Ok(new { data = Array.Empty<object>(), success = true });
    }

    [HttpPost("{userId:int}/payment-methods")]
    [Authorize]
    public IActionResult SavePaymentMethod(int userId, [FromBody] object body)
    {
        var callerId = User.GetUserId();
        if (callerId != userId && !User.IsAdmin()) return Forbid();
        return StatusCode(501, new { success = false, error = "La sauvegarde de méthodes de paiement sera disponible dans une prochaine version." });
    }

    [HttpDelete("{userId:int}/payment-methods/{methodId}")]
    [Authorize]
    public IActionResult DeletePaymentMethod(int userId, string methodId)
    {
        var callerId = User.GetUserId();
        if (callerId != userId && !User.IsAdmin()) return Forbid();
        return Ok(new { success = true });
    }

    /// <summary>Désactivation : mot de passe actuel (sauf compte Google) et code de l'application ou de secours.</summary>
    [HttpPost("2fa/disable")]
    [Authorize]
    public async Task<IActionResult> Disable2FA([FromBody] Disable2FARequestDto request)
    {
        var userId = User.GetUserId();
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return NotFound();
        if (!string.IsNullOrEmpty(user.PasswordHash))
        {
            if (string.IsNullOrEmpty(request.Password))
                return TwoFactorRefusal("mot_de_passe_requis", "Saisissez votre mot de passe actuel pour désactiver la double authentification.");
            bool ok;
            try { ok = BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash); }
            catch (BCrypt.Net.SaltParseException) { ok = false; }
            if (!ok) return TwoFactorRefusal("mot_de_passe_incorrect", "Mot de passe incorrect.");
        }
        var status = await _twoFactorService.GetTwoFactorStatusAsync(userId);
        if (status.IsEnabled && string.IsNullOrWhiteSpace(request.Code))
            return TwoFactorRefusal("code_requis", "Saisissez le code de votre application d'authentification, ou un code de secours.");
        try
        {
            await _twoFactorService.DisableAsync(userId, request.Code ?? "");
        }
        catch (TwoFactorException ex)
        {
            return TwoFactorRefusal(ex.Code, ex.Message);
        }
        return Ok(new { success = true, message = "Double authentification désactivée.", status = await _twoFactorService.GetTwoFactorStatusAsync(userId) });
    }
}
