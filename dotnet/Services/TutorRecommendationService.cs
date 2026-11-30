using System.Globalization;
using System.Text.RegularExpressions;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>Carte d'un répétiteur recommandé par WinAI : ce que le site et le mobile affichent sous la réponse.</summary>
public sealed class TutorRecommendationCard
{
    public int UserId { get; set; }
    public string Name { get; set; } = "";
    public string? AvatarUrl { get; set; }
    public string? Title { get; set; }
    public decimal? FromHourlyRateXaf { get; set; }
    public double? AverageRating { get; set; }
    public int ReviewCount { get; set; }
    public List<string> Subjects { get; set; } = new();
    public List<string> Levels { get; set; } = new();
    public bool IsDiplomaVerified { get; set; }
    public bool IsInPersonVerified { get; set; }
    public bool OffersOnline { get; set; }
    public bool OffersInPerson { get; set; }
    public List<string> EndorsedByInstitutions { get; set; } = new();
    public DateTime? NextAvailableSlot { get; set; }
    /// <summary>Matière pour laquelle il est recommandé : préremplie à l'ouverture de sa fiche.</summary>
    public string? Subject { get; set; }
}

/// <summary>Résultat d'une recommandation : critères appliqués et répétiteurs retenus (3 à 5, parfois aucun).</summary>
public sealed class TutorRecommendation
{
    /// <summary>Élève pour qui l'on cherche (l'enfant lié quand c'est un parent qui demande).</summary>
    public int? ForStudentUserId { get; set; }
    public string? ForStudentFirstName { get; set; }
    public string? Subject { get; set; }
    /// <summary>message (citée par l'utilisateur) | weak (point faible repéré dans ses résultats) | none.</summary>
    public string SubjectSource { get; set; } = "none";
    public List<string> WeakSubjects { get; set; } = new();
    public string? Level { get; set; }
    public string? City { get; set; }
    /// <summary>online | in_person | null (indifférent : présentiel dans sa ville ou en ligne).</summary>
    public string? Mode { get; set; }
    public decimal? MaxHourlyRateXaf { get; set; }
    /// <summary>Critères abandonnés faute de résultat (level, city, subject), dans l'ordre.</summary>
    public List<string> Relaxed { get; set; } = new();
    public List<TutorRecommendationCard> Tutors { get; set; } = new();
}

public interface ITutorRecommendationService
{
    /// <summary>Le message demande-t-il un répétiteur, des cours particuliers, du soutien scolaire ?</summary>
    bool IsTutorRequest(string? message);

    /// <summary>
    /// Répétiteurs à recommander à <paramref name="requesterUserId"/> (élève, ou parent pour son enfant lié) d'après son
    /// message et son profil. null si le rôle n'est pas concerné (professeur, établissement, administrateur).
    /// </summary>
    Task<TutorRecommendation?> RecommendAsync(int requesterUserId, string message, CancellationToken ct = default);
}

/// <summary>
/// Recommandation de répétiteurs par WinAI (30/11/2026). Le choix est fait ici, par la recherche publique des répétiteurs
/// (<see cref="ITutorProfileService.SearchAsync"/> : fiche complète, présentiel réservé aux vérifiés, disponibilités,
/// classement note x séances x réactivité) ; WinAI ne fait que présenter cette liste, sans pouvoir citer quelqu'un d'autre.
///
/// Critères, dans l'ordre :
///   1. matière citée dans le message, sinon le point faible de l'élève (questions ratées non résolues, puis moyenne
///      des quiz des 30 derniers jours sous 50 %) ;
///   2. sa classe réelle (« Mon programme », sinon le niveau du profil) ;
///   3. sa ville (présentiel dans sa ville ou en ligne ; « en ligne » ou « à domicile » dans le message restreignent) ;
///   4. un tarif horaire maximal s'il en donne un.
/// Sans résultat, on assouplit dans cet ordre : classe, ville, matière (jamais le budget). Les répétiteurs déjà attribués
/// à l'élève ne sont pas reproposés.
/// </summary>
public class TutorRecommendationService : ITutorRecommendationService
{
    public const int MaxTutors = 5;
    private static readonly TimeSpan WeakWindow = TimeSpan.FromDays(30);
    private const decimal WeakAverageBelow = 50m;

    private static readonly Regex Intent = new(
        @"\b(repetiteurs?|repetitrices?|tuteurs?|tutrices?|encadreurs?|encadreuses?|precepteurs?|coachs? scolaires?"
        + @"|cours (particuliers?|prives?|a domicile|de soutien|de renfort|de renforcement|de rattrapage|a la maison)"
        + @"|soutien scolaire|prof(esseur)?s? particuliers?|prof(esseur)?s? a domicile"
        + @"|tutors?|tutoring|private (lessons?|tutors?|classes?|teachers?)|home tutors?|extra (lessons?|classes?))\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OnlineHint = new(@"\b(en ligne|online|visio|a distance|remote)\b", RegexOptions.Compiled);
    private static readonly Regex InPersonHint = new(@"\b(a domicile|a la maison|chez moi|en presentiel|presentiel|in person|at home|home tutors?)\b", RegexOptions.Compiled);
    private static readonly Regex Budget = new(@"(\d[\d .]{1,8}\d|\d{3,})\s*(f\b|fcfa|xaf|francs?|frs?)", RegexOptions.Compiled);

    /// <summary>Mots courants vers une matière du référentiel (clé sans accents, minuscules).</summary>
    private static readonly (string Key, string Subject)[] SubjectWords =
    {
        ("maths", "Mathématiques"), ("math", "Mathématiques"), ("mathematiques", "Mathématiques"), ("mathematics", "Mathématiques"),
        ("physique chimie", "Physique"), ("physique", "Physique"), ("physics", "Physique"), ("pct", "Physique"),
        ("chimie", "Chimie"), ("chemistry", "Chimie"),
        ("svt", "SVT"), ("biologie", "SVT"), ("biology", "SVT"), ("sciences de la vie", "SVT"),
        ("francais", "Français"), ("french", "Français"),
        ("philosophie", "Philosophie"), ("philo", "Philosophie"), ("philosophy", "Philosophie"),
        ("anglais", "Anglais"), ("english language", "English Language"), ("english", "Anglais"),
        ("histoire geo", "Histoire-Géo"), ("histoire", "Histoire-Géo"), ("geographie", "Histoire-Géo"), ("history", "Histoire-Géo"),
        ("geography", "Geography"),
        ("informatique", "Informatique"), ("computer science", "Computer Science / ICT"), ("ict", "Computer Science / ICT"),
        ("economie", "Économie"), ("economics", "Économie"),
        ("comptabilite", "Accounting & Commerce"), ("accounting", "Accounting & Commerce"),
        ("literature", "Literature in English"),
    };

    private readonly ApplicationDbContext _db;
    private readonly ITutorProfileService _tutors;
    private readonly ILogger<TutorRecommendationService> _logger;

    public TutorRecommendationService(ApplicationDbContext db, ITutorProfileService tutors, ILogger<TutorRecommendationService> logger)
    {
        _db = db; _tutors = tutors; _logger = logger;
    }

    public bool IsTutorRequest(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        return Intent.IsMatch(TutorReferential.Key(message));
    }

    /// <summary>Matière citée dans le message (référentiel, alias, mots courants), sinon null.</summary>
    public static string? SubjectFromMessage(string? message)
    {
        var key = " " + TutorReferential.Key(message) + " ";
        if (key.Trim().Length == 0) return null;
        foreach (var s in TutorReferential.SecondarySubjects.Concat(TutorReferential.SuperiorSubjects).Concat(TutorReferential.Aliases.Keys))
        {
            var k = TutorReferential.Key(s);
            if (k.Length >= 3 && key.Contains(" " + k + " ", StringComparison.Ordinal)) return TutorReferential.Canonical(s);
        }
        foreach (var (k, subject) in SubjectWords)
            if (key.Contains(" " + k + " ", StringComparison.Ordinal)) return subject;
        return null;
    }

    /// <summary>Tarif horaire maximal donné dans le message (« 3000 F », « 5 000 FCFA »), sinon null.</summary>
    public static decimal? BudgetFromMessage(string? message)
    {
        var m = Budget.Match(TutorReferential.Key(message));
        if (!m.Success) return null;
        var digits = new string(m.Groups[1].Value.Where(char.IsDigit).ToArray());
        return decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v >= 500 && v <= 1_000_000 ? v : null;
    }

    /// <summary>online | in_person | null selon le message.</summary>
    public static string? ModeFromMessage(string? message)
    {
        var key = TutorReferential.Key(message);
        if (OnlineHint.IsMatch(key)) return "online";
        if (InPersonHint.IsMatch(key)) return "in_person";
        return null;
    }

    public async Task<TutorRecommendation?> RecommendAsync(int requesterUserId, string message, CancellationToken ct = default)
    {
        var requester = await _db.Users.AsNoTracking().Where(u => u.Id == requesterUserId)
            .Select(u => new { u.Id, u.Role, u.City, u.Level, u.FirstName }).FirstOrDefaultAsync(ct);
        if (requester == null) return null;

        int? studentId = null;
        string? studentFirstName = null;
        string? city = requester.City;
        string? profileLevel = null;
        if (requester.Role == "student")
        {
            studentId = requester.Id;
            profileLevel = requester.Level;
        }
        else if (requester.Role == "parent")
        {
            // Parent : l'enfant lié nommé dans le message, sinon l'enfant unique. Plusieurs enfants sans prénom cité :
            // recommandation sur les seuls critères du message (matière, ville du parent, budget).
            var children = await _db.ParentStudentLinks.AsNoTracking()
                .Where(l => l.ParentId == requesterUserId && l.Status == "accepted")
                .Select(l => new { l.Student!.Id, l.Student.FirstName, l.Student.City, l.Student.Level }).ToListAsync(ct);
            var key = " " + TutorReferential.Key(message) + " ";
            var child = children.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.FirstName)
                    && key.Contains(" " + TutorReferential.Key(c.FirstName) + " ", StringComparison.Ordinal))
                ?? (children.Count == 1 ? children[0] : null);
            if (child != null)
            {
                studentId = child.Id;
                studentFirstName = child.FirstName;
                city = string.IsNullOrWhiteSpace(child.City) ? requester.City : child.City;
                profileLevel = child.Level;
            }
        }
        else return null;

        var rec = new TutorRecommendation
        {
            ForStudentUserId = studentId,
            ForStudentFirstName = studentFirstName,
            City = string.IsNullOrWhiteSpace(city) ? null : city.Trim(),
            Mode = ModeFromMessage(message),
            MaxHourlyRateXaf = BudgetFromMessage(message),
        };

        if (studentId is int sid)
        {
            rec.Level = await CurriculumContext.GradeAsync(_db, sid, profileLevel, ct);
            rec.WeakSubjects = await WeakSubjectsAsync(sid, ct);
        }

        rec.Subject = SubjectFromMessage(message);
        if (rec.Subject != null) rec.SubjectSource = "message";
        else if (rec.WeakSubjects.Count > 0) { rec.Subject = rec.WeakSubjects[0]; rec.SubjectSource = "weak"; }

        var exclude = new HashSet<int> { requesterUserId };
        if (studentId is int s2)
        {
            exclude.Add(s2);
            var assigned = await _db.TutorAssignmentBeneficiaries.AsNoTracking()
                .Where(b => b.StudentUserId == s2 && b.TutorAssignment!.Status == TutorAssignmentStatuses.Active)
                .Select(b => b.TutorAssignment!.TutorProfile!.UserId).ToListAsync(ct);
            exclude.UnionWith(assigned);
        }

        rec.Tutors = await SearchWithRelaxationAsync(rec, exclude);
        return rec;
    }

    /// <summary>Matières faibles : questions ratées non résolues (les plus nombreuses d'abord), puis quiz sous 50 % sur 30 jours.</summary>
    private async Task<List<string>> WeakSubjectsAsync(int studentId, CancellationToken ct)
    {
        var since = DateTime.UtcNow - WeakWindow;
        var mistakes = await _db.QuizMistakes.AsNoTracking()
            .Where(m => m.UserId == studentId && !m.IsResolved && m.Subject != null && m.Subject != "")
            .GroupBy(m => m.Subject!).Select(g => new { Subject = g.Key, N = g.Count() })
            .OrderByDescending(x => x.N).Take(5).ToListAsync(ct);
        var averages = await _db.QuizAttempts.AsNoTracking()
            .Where(a => a.UserId == studentId && a.CompletedAt >= since)
            .Join(_db.Quizzes.AsNoTracking(), a => a.QuizId, q => q.Id, (a, q) => new { q.Subject, a.Score })
            .GroupBy(x => x.Subject).Select(g => new { Subject = g.Key, Avg = g.Average(x => x.Score), N = g.Count() })
            .ToListAsync(ct);

        var list = new List<string>();
        void Add(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            var c = TutorReferential.Canonical(s);
            if (!list.Any(x => TutorReferential.Key(x) == TutorReferential.Key(c))) list.Add(c);
        }
        foreach (var m in mistakes) Add(m.Subject);
        foreach (var a in averages.Where(a => a.Avg < WeakAverageBelow).OrderBy(a => a.Avg)) Add(a.Subject);
        return list.Take(3).ToList();
    }

    private async Task<List<TutorRecommendationCard>> SearchWithRelaxationAsync(TutorRecommendation rec, HashSet<int> exclude)
    {
        var level = rec.Level;
        var city = rec.City;
        var subject = rec.Subject;
        string? SearchMode() => rec.Mode == "in_person" ? (city == null ? null : "in_person") : rec.Mode;

        for (var step = 0; step < 4; step++)
        {
            List<TutorSearchResultDto> found;
            try
            {
                found = await _tutors.SearchAsync(subject, level, rec.MaxHourlyRateXaf, verifiedOnly: false, page: 1, pageSize: 20,
                    mode: SearchMode(), city: city);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Recommandation de répétiteurs : recherche impossible");
                return new();
            }
            var kept = found.Where(t => !exclude.Contains(t.UserId)).Take(MaxTutors).ToList();
            if (kept.Count > 0) return kept.Select(t => Card(t, subject)).ToList();

            // Assouplissement : classe, puis ville (et le présentiel qui en dépend), puis matière. Jamais le budget.
            if (level != null) { level = null; rec.Relaxed.Add("level"); }
            else if (city != null) { city = null; rec.Relaxed.Add("city"); if (rec.Mode == "in_person") rec.Mode = null; }
            else if (subject != null) { subject = null; rec.Relaxed.Add("subject"); }
            else break;
        }
        return new();
    }

    private static TutorRecommendationCard Card(TutorSearchResultDto t, string? subject) => new()
    {
        UserId = t.UserId,
        Name = string.IsNullOrWhiteSpace(t.FullName) ? $"Répétiteur {t.UserId}" : t.FullName!.Trim(),
        AvatarUrl = t.AvatarUrl,
        // Texte saisi par le répétiteur, transmis à WinAI : borné pour ne pas servir de consigne détournée.
        Title = string.IsNullOrWhiteSpace(t.Title) ? null : (t.Title!.Length > 80 ? t.Title[..80] : t.Title).Trim(),
        FromHourlyRateXaf = t.FromHourlyRateXaf ?? t.HourlyRateXaf,
        AverageRating = t.AverageRating is double r ? Math.Round(r, 1) : null,
        ReviewCount = t.ReviewCount,
        Subjects = t.Subjects.Take(6).ToList(),
        Levels = t.Levels.Take(6).ToList(),
        IsDiplomaVerified = t.IsDiplomaVerified,
        IsInPersonVerified = t.IsInPersonVerified,
        OffersOnline = t.OffersOnline,
        OffersInPerson = t.OffersInPerson,
        EndorsedByInstitutions = t.EndorsedByInstitutions.Take(3).ToList(),
        NextAvailableSlot = t.NextAvailableSlot,
        Subject = subject ?? t.Subjects.FirstOrDefault(),
    };
}
