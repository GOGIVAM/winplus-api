using System.Linq.Expressions;
using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services.Entitlements;

/// <summary>
/// Règles chiffrées des licences d'établissement (étude 9.7b section 2.3,
/// décision 18.21). Seul endroit où elles vivent.
/// </summary>
/// <summary>
/// Prix, réductions par mode, minimum et essai de la licence, réglables par l'admin (réglages de plateforme
/// « license.* », 03/12/2026). <see cref="Default"/> reprend les valeurs décidées par Georges le 03/12/2026.
/// </summary>
public sealed record LicensePricing(int PriceSchool, int PriceEstablishment, int PriceNetwork, int PrepaPercent,
    int TutoringPercent, int MinSchool, int MinPrepa, int MinTutoring, int TrialSchool, int TrialPrepa, int TrialTutoring)
{
    public static readonly LicensePricing Default = new(6000, 4800, 3600, 85, 70, 20, 10, 5, 30, 20, 10);

    public static LicensePricing From(Backend.Services.IPlatformSettings? s)
    {
        if (s == null) return Default;
        try
        {
            return new(
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicensePriceSchool),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicensePriceEstablishment),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicensePriceNetwork),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicensePrepaPercent),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicenseTutoringPercent),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicenseMinSeatsSchool),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicenseMinSeatsPrepa),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicenseMinSeatsTutoring),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicenseTrialSeatsSchool),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicenseTrialSeatsPrepa),
                s.GetInt(Backend.Services.PlatformSettingDefinitions.LicenseTrialSeatsTutoring));
        }
        catch
        {
            return Default;
        }
    }

    /// <summary>Lecture depuis les services de la requête (contrôleurs) ; défauts hors injection (tests).</summary>
    public static LicensePricing From(IServiceProvider? services) =>
        From(services?.GetService(typeof(Backend.Services.IPlatformSettings)) as Backend.Services.IPlatformSettings);
}

public static class LicensePolicy
{
    /// <summary>Minimum d'une école ; voir <see cref="MinStudentSeatsFor"/> pour les autres modes.</summary>
    public const int MinStudentSeats = 20;
    public const int StudentsPerTeacherSeat = 15;
    public const int MinTeacherSeats = 3;
    public const int TrialSeats = 30;
    public const int DefaultTrialDays = 30;
    public const int GraceDays = 3;
    public const int RenewalNoticeDays = 30;

    /// <summary>Bonus WinAI ajouté au plan personnel de chaque élève titulaire d'un siège.</summary>
    public const long StudentBonusTokens = 400_000;
    /// <summary>Référence WinAI minimale d'un enseignant titulaire d'un siège.</summary>
    public const long TeacherReferenceTokens = 1_000_000;
    /// <summary>Budget WinAI de l'établissement pour ses propres fonctions IA, par siège et par an.</summary>
    public const long AiBudgetPerSeatPerYear = 20_000;
    /// <summary>Part du professeur titulaire d'un siège enseignant : celle du plan Pro (18.21).</summary>
    public const int TeacherSeatRevenueSharePercent = 75;

    /// <summary>
    /// Minimum de places élèves selon le mode de l'établissement (décision de Georges du 03/12/2026) : école 20,
    /// prépa 10, groupe de tutorat 5. Même grille de prix pour les trois modes.
    /// </summary>
    public static int MinStudentSeatsFor(string? mode, LicensePricing? p = null)
    {
        p ??= LicensePricing.Default;
        return mode switch
        {
            Backend.Utils.InstitutionModes.Tutorat => p.MinTutoring,
            Backend.Utils.InstitutionModes.Prepa => p.MinPrepa,
            _ => p.MinSchool,
        };
    }

    /// <summary>Places de l'essai selon le mode (03/12/2026) : école 30, prépa 20, groupe de tutorat 10.</summary>
    public static int TrialSeatsFor(string? mode, LicensePricing? p = null)
    {
        p ??= LicensePricing.Default;
        return mode switch
        {
            Backend.Utils.InstitutionModes.Tutorat => p.TrialTutoring,
            Backend.Utils.InstitutionModes.Prepa => p.TrialPrepa,
            _ => p.TrialSchool,
        };
    }

    /// <summary>
    /// Prix TTC par élève et par an selon le volume, pour une école. Décision de Georges du 03/12/2026 : le groupe
    /// de tutorat est moins cher que la prépa, elle-même moins chère que l'école (voir <see cref="ModePricePercent"/>).
    /// </summary>
    public static decimal YearlyPricePerSeat(int seats, LicensePricing? p = null)
    {
        p ??= LicensePricing.Default;
        return seats switch
        {
            >= 1000 => p.PriceNetwork,
            >= 200 => p.PriceEstablishment,
            _ => p.PriceSchool,
        };
    }

    /// <summary>Part du prix de l'école selon le mode : prépa 85 % (−15 %), groupe de tutorat 70 % (−30 %).</summary>
    public static int ModePricePercent(string? mode, LicensePricing? p = null)
    {
        p ??= LicensePricing.Default;
        return mode switch
        {
            Backend.Utils.InstitutionModes.Tutorat => p.TutoringPercent,
            Backend.Utils.InstitutionModes.Prepa => p.PrepaPercent,
            _ => 100,
        };
    }

    /// <summary>Prix TTC par élève et par an selon le volume et le mode (arrondi au franc).</summary>
    public static decimal YearlyPricePerSeat(int seats, string? mode, LicensePricing? p = null) =>
        Math.Round(YearlyPricePerSeat(seats, p) * ModePricePercent(mode, p) / 100m, 0, MidpointRounding.AwayFromZero);

    public static string TierFor(int seats) => seats switch
    {
        >= 1000 => LicenseTiers.Network,
        >= 200 => LicenseTiers.Establishment,
        _ => LicenseTiers.School,
    };

    public static int TeacherSeatsFor(int students) =>
        Math.Max(MinTeacherSeats, (int)Math.Ceiling(students / (double)StudentsPerTeacherSeat));

    /// <summary>
    /// Fin d'une licence commencée à <paramref name="start"/> : 31 juillet de
    /// l'année scolaire en cours (une licence prise en août court jusqu'au
    /// 31 juillet suivant), ou trois mois pour une licence trimestrielle.
    /// </summary>
    public static DateTime EndFor(string term, DateTime start)
    {
        if (term == LicenseTerms.Quarter) return start.AddMonths(3);
        var year = start.Month >= 8 ? start.Year + 1 : start.Year;
        return new DateTime(year, 7, 31, 23, 59, 59, DateTimeKind.Utc);
    }

    /// <summary>Prix par siège pour la période : l'année scolaire (11 mois) au tarif plein, le trimestre aux 3/11.</summary>
    public static decimal PricePerSeatFor(string term, decimal yearlyPerSeat) =>
        term == LicenseTerms.Quarter ? Math.Round(yearlyPerSeat * 3m / 11m, 0, MidpointRounding.AwayFromZero) : yearlyPerSeat;

    public static Expression<Func<InstitutionLicense, bool>> InForce(DateTime now) => l =>
        ((l.Status == LicenseStatuses.Active || l.Status == LicenseStatuses.Trialing) && l.StartDate <= now && l.EndDate > now)
        || (l.Status == LicenseStatuses.PastDue && l.GraceUntil != null && l.GraceUntil > now);
}

public sealed record LicenseQuote(
    int StudentSeats, int TeacherSeats, string Tier, string Term, decimal PricePerSeatTtc, decimal ListPriceTtc,
    decimal DiscountTtc, decimal AmountDueTtc, DateTime StartsAt, DateTime EndsAt, int? PromoCodeId, string? PromoError);

/// <summary>
/// Devis d'un ajout de sièges en cours de licence (lot 5, étape 17) : prix par siège de la licence, au prorata des
/// jours restants sur la période payée.
/// </summary>
public sealed record SeatsQuote(int AddedSeats, int StudentSeats, int TeacherSeats, decimal PricePerSeatTtc,
    int DaysLeft, int TermDays, decimal AmountDueTtc, DateTime EndsAt);

/// <summary>Reçu d'un paiement de licence (achat, renouvellement ou ajout de sièges), tiré du portefeuille.</summary>
public sealed record LicenseReceipt(long Id, string Number, DateTime PaidAt, decimal AmountTtc, string Kind, string Description,
    int LicenseId, Guid LicensePublicId, DateTime PeriodStart, DateTime PeriodEnd, string Status);

public static class LicenseReceiptKinds
{
    public const string Purchase = "purchase";
    public const string Renewal = "renewal";
    public const string Seats = "seats";
}

public sealed class LicenseException : Exception
{
    public int StatusCode { get; }
    public LicenseException(string message, int statusCode = 400) : base(message) { StatusCode = statusCode; }
}

/// <summary>
/// Licences d'établissement (lot 9.7b étape 4) : devis, souscription et
/// renouvellement payés par le portefeuille de l'établissement, licence
/// d'essai par promotion (une seule fois par établissement), licence négociée
/// créée par l'administration, sièges élèves (rattachement accepté) et
/// enseignants (affiliation acceptée), budget WinAI de l'établissement.
/// </summary>
public class InstitutionLicenseService
{
    private readonly ApplicationDbContext _db;
    private readonly IWalletService _wallet;
    private readonly IPromotionService _promotions;
    private readonly IEntitlementService _entitlements;

    private readonly Backend.Services.IPlatformSettings? _settings;

    public InstitutionLicenseService(ApplicationDbContext db, IWalletService wallet, IPromotionService promotions, IEntitlementService entitlements,
        Backend.Services.IPlatformSettings? settings = null)
    {
        _db = db;
        _wallet = wallet;
        _promotions = promotions;
        _entitlements = entitlements;
        _settings = settings;
    }

    /// <summary>Prix, minimum et essai en vigueur (réglages de l'admin, défauts sinon).</summary>
    public LicensePricing Pricing => LicensePricing.From(_settings);

    /// <summary>Instance construite hors injection (contrôleurs instanciés directement, tâches).</summary>
    public static InstitutionLicenseService For(ApplicationDbContext db, IServiceProvider? services = null) =>
        (services?.GetService(typeof(InstitutionLicenseService)) as InstitutionLicenseService)
        ?? new InstitutionLicenseService(db, new WalletService(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<WalletService>.Instance),
            new PromotionService(db), new EntitlementService(db, new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())),
            services?.GetService(typeof(Backend.Services.IPlatformSettings)) as Backend.Services.IPlatformSettings);

    public async Task<InstitutionLicense?> CurrentAsync(int institutionId, DateTime now, CancellationToken ct = default) =>
        await _db.Set<InstitutionLicense>().Include(l => l.Seats)
            .Where(l => l.InstitutionId == institutionId).Where(LicensePolicy.InForce(now))
            .OrderByDescending(l => l.EndDate).FirstOrDefaultAsync(ct);

    /// <summary>Mode effectif de l'établissement (école par défaut), qui règle le minimum et l'essai.</summary>
    public async Task<string> ModeAsync(int institutionId, CancellationToken ct = default)
    {
        var inst = await _db.Institutions.AsNoTracking().Where(i => i.Id == institutionId)
            .Select(i => new { i.Mode, i.Type }).FirstOrDefaultAsync(ct);
        return Backend.Utils.InstitutionModes.Effective(inst?.Mode, inst?.Type);
    }

    public async Task<LicenseQuote> QuoteAsync(int actingUserId, int institutionId, int students, string? term, string? promoCode, CancellationToken ct = default)
    {
        var mode = await ModeAsync(institutionId, ct);
        var pricing = Pricing;
        var min = LicensePolicy.MinStudentSeatsFor(mode, pricing);
        if (students < min)
            throw new LicenseException($"Une licence compte au moins {min} sièges élèves.");
        var t = term == LicenseTerms.Quarter ? LicenseTerms.Quarter : LicenseTerms.SchoolYear;
        var now = DateTime.UtcNow;
        var perSeat = LicensePolicy.PricePerSeatFor(t, LicensePolicy.YearlyPricePerSeat(students, mode, pricing));
        var list = perSeat * students;
        var offer = await _promotions.QuoteAsync(actingUserId,
            new PromotionContext(PromoCodeScopes.InstitutionLicense, list, InstitutionId: institutionId), promoCode, ct);
        var discount = offer.Valid && offer.TrialDays == null ? offer.Discount : 0;
        return new LicenseQuote(students, LicensePolicy.TeacherSeatsFor(students), LicensePolicy.TierFor(students), t, perSeat, list,
            discount, Math.Max(0, list - discount), now, LicensePolicy.EndFor(t, now),
            discount > 0 ? offer.Promo?.Id : null, !string.IsNullOrWhiteSpace(promoCode) && !offer.Valid ? offer.Error : null);
    }

    private async Task<int> HolderAsync(int institutionId, int actingUserId) =>
        await InstitutionWallet.ResolveHolderAsync(_db, institutionId, actingUserId);

    /// <summary>Souscription payée par le portefeuille de l'établissement (une licence en vigueur à la fois ; un essai est remplacé).</summary>
    public async Task<InstitutionLicense> PurchaseAsync(int actingUserId, int institutionId, int students, string? term, string? promoCode, bool autoRenew, CancellationToken ct = default)
    {
        var q = await QuoteAsync(actingUserId, institutionId, students, term, promoCode, ct);
        if (q.PromoError != null) throw new LicenseException(q.PromoError);
        var now = DateTime.UtcNow;
        var current = await CurrentAsync(institutionId, now, ct);
        if (current != null && current.Status != LicenseStatuses.Trialing)
            throw new LicenseException("Une licence est déjà en cours : ajoutez des sièges ou attendez son renouvellement.", 409);

        var holder = await HolderAsync(institutionId, actingUserId);
        var license = new InstitutionLicense
        {
            InstitutionId = institutionId, Tier = q.Tier, Term = q.Term, Status = LicenseStatuses.Active,
            StartDate = now, EndDate = q.EndsAt, StudentSeats = students, TeacherSeats = q.TeacherSeats,
            PricePerSeatTtc = q.PricePerSeatTtc, TotalPriceTtc = q.AmountDueTtc, AutoRenew = autoRenew,
            AiBudgetTokens = AiBudget(students, q.Term), PromoCodeId = q.PromoCodeId, CreatedByUserId = actingUserId, CreatedAt = now,
        };
        try
        {
            await _wallet.RunLockedAsync(holder, async () =>
            {
                _db.Set<InstitutionLicense>().Add(license);
                await _db.SaveChangesAsync(ct);
                if (q.AmountDueTtc > 0)
                    await _wallet.DebitAsync(new WalletEntry(holder, WalletEntryTypes.InstitutionLicensePayment, q.AmountDueTtc,
                        $"institution_license:{license.Id}:{license.StartDate:yyyyMMdd}", $"Licence WinPlus ({students} élèves)",
                        "InstitutionLicense", license.Id, OwnerType: WalletOwnerTypes.Institution));
                if (current != null)
                {
                    // L'essai est remplacé : ses sièges passent sur la licence payée.
                    current.Status = LicenseStatuses.Cancelled;
                    current.EndDate = now;
                    foreach (var seat in current.Seats.Where(s => s.ReleasedAt == null))
                    {
                        seat.LicenseId = license.Id;
                    }
                }
                await _db.SaveChangesAsync(ct);
                return true;
            });
        }
        catch (InsufficientWalletBalanceException ex)
        {
            _db.Entry(license).State = EntityState.Detached;
            throw new LicenseException(ex.Message, 402);
        }
        if (q.PromoCodeId is int pid)
            await _promotions.RecordUsageAsync(pid, actingUserId, null, null, PromoCodeScopes.InstitutionLicense, q.DiscountTtc, ct);
        await AutoAssignAllAsync(license, ct);
        _entitlements.Invalidate();
        return license;
    }

    private static long AiBudget(int seats, string term) =>
        LicensePolicy.AiBudgetPerSeatPerYear * seats * (term == LicenseTerms.Quarter ? 3 : 11) / 11;

    /// <summary>Licence d'essai ouverte par une promotion « trial_days » visant les licences (une seule fois par établissement).</summary>
    public async Task<InstitutionLicense> StartTrialAsync(int actingUserId, int institutionId, string? promoCode, CancellationToken ct = default)
    {
        if (await _db.Set<InstitutionLicense>().AnyAsync(l => l.InstitutionId == institutionId, ct))
            throw new LicenseException("L'essai n'est ouvert qu'une fois, à un établissement qui n'a jamais eu de licence.", 409);
        var offer = await _promotions.QuoteAsync(actingUserId,
            new PromotionContext(PromoCodeScopes.InstitutionLicense, 0, InstitutionId: institutionId), promoCode, ct);
        if (!offer.Valid || offer.TrialDays is not int days)
            throw new LicenseException(offer.Error ?? "Aucune offre d'essai n'est disponible pour votre établissement.");
        var now = DateTime.UtcNow;
        var trialSeats = LicensePolicy.TrialSeatsFor(await ModeAsync(institutionId, ct), Pricing);
        var license = new InstitutionLicense
        {
            InstitutionId = institutionId, Tier = LicenseTiers.Trial, Term = LicenseTerms.Quarter, Status = LicenseStatuses.Trialing,
            StartDate = now, EndDate = now.AddDays(days), StudentSeats = trialSeats,
            TeacherSeats = LicensePolicy.TeacherSeatsFor(trialSeats), PricePerSeatTtc = 0, TotalPriceTtc = 0,
            AiBudgetTokens = LicensePolicy.AiBudgetPerSeatPerYear * trialSeats * days / 330,
            PromoCodeId = offer.Promo!.Id, CreatedByUserId = actingUserId, CreatedAt = now,
        };
        _db.Set<InstitutionLicense>().Add(license);
        await _db.SaveChangesAsync(ct);
        await _promotions.RecordUsageAsync(offer.Promo.Id, actingUserId, null, null, PromoCodeScopes.InstitutionLicense, 0, ct);
        await AutoAssignAllAsync(license, ct);
        _entitlements.Invalidate();
        return license;
    }

    /// <summary>Licence négociée par l'administration (prix par siège libre, débit du portefeuille facultatif).</summary>
    public async Task<InstitutionLicense> AdminCreateAsync(int adminId, int institutionId, int students, int? teacherSeats, decimal pricePerSeat,
        DateTime? start, DateTime? end, bool chargeWallet, string? notes, CancellationToken ct = default)
    {
        if (!await _db.Institutions.AnyAsync(i => i.Id == institutionId && !i.IsDeleted, ct)) throw new LicenseException("Établissement introuvable.", 404);
        if (students < 1) throw new LicenseException("Nombre de sièges invalide.");
        if (pricePerSeat < 0) throw new LicenseException("Prix invalide.");
        var now = DateTime.UtcNow;
        var s = start ?? now;
        var e = end ?? LicensePolicy.EndFor(LicenseTerms.SchoolYear, s);
        if (e <= s) throw new LicenseException("La fin doit suivre le début.");
        if (await _db.Set<InstitutionLicense>().Where(l => l.InstitutionId == institutionId).AnyAsync(LicensePolicy.InForce(now), ct))
            throw new LicenseException("Cet établissement a déjà une licence en cours.", 409);
        var license = new InstitutionLicense
        {
            InstitutionId = institutionId, Tier = LicenseTiers.Negotiated, Term = (e - s).TotalDays > 120 ? LicenseTerms.SchoolYear : LicenseTerms.Quarter,
            Status = LicenseStatuses.Active, StartDate = s, EndDate = e, StudentSeats = students,
            TeacherSeats = teacherSeats ?? LicensePolicy.TeacherSeatsFor(students), PricePerSeatTtc = pricePerSeat,
            TotalPriceTtc = pricePerSeat * students, IsNegotiated = true,
            AiBudgetTokens = (long)(LicensePolicy.AiBudgetPerSeatPerYear * students * Math.Max(1, (e - s).TotalDays) / 330),
            CreatedByUserId = adminId, Notes = notes, CreatedAt = now,
        };
        _db.Set<InstitutionLicense>().Add(license);
        await _db.SaveChangesAsync(ct);
        if (chargeWallet && license.TotalPriceTtc > 0)
        {
            var holder = await _db.Institutions.Where(i => i.Id == institutionId).Select(i => i.WalletOwnerUserId).FirstOrDefaultAsync(ct)
                ?? throw new LicenseException("L'établissement n'a pas encore de portefeuille : créez la licence sans débit.");
            try
            {
                await _wallet.RunLockedAsync(holder, async () =>
                {
                    await _wallet.DebitAsync(new WalletEntry(holder, WalletEntryTypes.InstitutionLicensePayment, license.TotalPriceTtc,
                        $"institution_license:{license.Id}:{license.StartDate:yyyyMMdd}", $"Licence WinPlus négociée ({students} élèves)",
                        "InstitutionLicense", license.Id, CreatedByUserId: adminId, OwnerType: WalletOwnerTypes.Institution));
                    return true;
                });
            }
            catch (InsufficientWalletBalanceException ex)
            {
                _db.Set<InstitutionLicense>().Remove(license);
                await _db.SaveChangesAsync(ct);
                throw new LicenseException(ex.Message, 402);
            }
        }
        await AutoAssignAllAsync(license, ct);
        _entitlements.Invalidate();
        return license;
    }

    // ── Sièges ──────────────────────────────────────────────────────────────

    private async Task<bool> IsEligibleAsync(int institutionId, string kind, int userId, CancellationToken ct) =>
        kind == SeatKinds.Student
            ? await _db.InstitutionStudents.AnyAsync(s => s.InstitutionId == institutionId && s.StudentId == userId && s.IsActive
                                                        && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted, ct)
            : await _db.InstitutionTeacherLinks.AnyAsync(l => l.InstitutionId == institutionId && l.TeacherId == userId && l.Status == "accepted", ct);

    /// <summary>
    /// Attribue un siège. Élève : rattachement accepté (17.14) ; enseignant :
    /// affiliation acceptée. Un siège libéré peut être réattribué une fois par
    /// période (au plus autant de libérations que de sièges).
    /// </summary>
    public async Task<InstitutionSeat> AssignSeatAsync(int institutionId, string kind, int userId, int? actorId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var license = await CurrentAsync(institutionId, now, ct) ?? throw new LicenseException("Aucune licence en cours.", 404);
        if (kind is not (SeatKinds.Student or SeatKinds.Teacher)) throw new LicenseException("Type de siège invalide.");
        if (!await IsEligibleAsync(institutionId, kind, userId, ct))
            throw new LicenseException(kind == SeatKinds.Student
                ? "L'élève doit d'abord accepter son rattachement à l'établissement."
                : "Le professeur doit d'abord être affilié à l'établissement.");
        var existing = license.Seats.FirstOrDefault(s => s.UserId == userId && s.Kind == kind && s.ReleasedAt == null);
        if (existing != null) return existing;
        var capacity = kind == SeatKinds.Student ? license.StudentSeats : license.TeacherSeats;
        var active = license.Seats.Count(s => s.Kind == kind && s.ReleasedAt == null);
        if (active >= capacity) throw new LicenseException("Tous les sièges de la licence sont attribués : ajoutez des sièges.", 409);
        var released = license.Seats.Count(s => s.Kind == kind && s.ReleasedAt != null);
        if (released > 0 && active + released >= capacity * 2)
            throw new LicenseException("Chaque siège ne peut être réattribué qu'une fois par période.", 409);
        var seat = new InstitutionSeat { LicenseId = license.Id, Kind = kind, UserId = userId, AssignedAt = now, AssignedByUserId = actorId };
        _db.Set<InstitutionSeat>().Add(seat);
        await _db.SaveChangesAsync(ct);
        _entitlements.Invalidate();
        return seat;
    }

    public async Task ReleaseSeatAsync(int institutionId, int seatId, CancellationToken ct = default)
    {
        var seat = await _db.Set<InstitutionSeat>().Include(s => s.License)
            .FirstOrDefaultAsync(s => s.Id == seatId && s.License!.InstitutionId == institutionId, ct)
            ?? throw new LicenseException("Siège introuvable.", 404);
        seat.ReleasedAt ??= DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        _entitlements.Invalidate();
    }

    /// <summary>Attribution automatique au rattachement accepté (élève) ou à l'affiliation acceptée (enseignant), s'il reste un siège.</summary>
    public async Task TryAutoAssignAsync(int institutionId, string kind, int userId, CancellationToken ct = default)
    {
        try { await AssignSeatAsync(institutionId, kind, userId, null, ct); }
        catch (LicenseException) { /* pas de licence, ou plus de siège : rien à faire */ }
    }

    private async Task AutoAssignAllAsync(InstitutionLicense license, CancellationToken ct)
    {
        var students = await _db.InstitutionStudents.AsNoTracking()
            .Where(s => s.InstitutionId == license.InstitutionId && s.IsActive && s.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted)
            .OrderBy(s => s.RespondedAt ?? s.CreatedAt).Select(s => s.StudentId).ToListAsync(ct);
        foreach (var id in students) await TryAutoAssignAsync(license.InstitutionId, SeatKinds.Student, id, ct);
        var teachers = await _db.InstitutionTeacherLinks.AsNoTracking()
            .Where(l => l.InstitutionId == license.InstitutionId && l.Status == "accepted")
            .OrderBy(l => l.UpdatedAt).Select(l => l.TeacherId).ToListAsync(ct);
        foreach (var id in teachers) await TryAutoAssignAsync(license.InstitutionId, SeatKinds.Teacher, id, ct);
    }

    // ── Ajout de sièges, résiliation, reçus (lot 5, étape 17) ──────────────

    /// <summary>Clé d'idempotence d'un ajout de sièges ; son préfixe range le reçu parmi les ajouts.</summary>
    public const string SeatsKeyPrefix = "institution_license_seats:";

    private async Task<InstitutionLicense> PaidLicenseAsync(int institutionId, DateTime now, CancellationToken ct)
    {
        var l = await CurrentAsync(institutionId, now, ct) ?? throw new LicenseException("Aucune licence en cours.", 404);
        if (l.Status == LicenseStatuses.Trialing)
            throw new LicenseException("Pendant l'essai, souscrivez une licence : elle reprend les sièges déjà attribués.", 409);
        if (l.Status == LicenseStatuses.PastDue)
            throw new LicenseException("Le renouvellement est en attente : rechargez d'abord le portefeuille de l'établissement.", 409);
        return l;
    }

    private static SeatsQuote SeatsQuoteFor(InstitutionLicense l, int extra, DateTime now)
    {
        if (extra < 1 || extra > 5000) throw new LicenseException("Indiquez le nombre de sièges élèves à ajouter (1 à 5000).");
        var termDays = Math.Max(1, (int)Math.Ceiling((l.EndDate - l.StartDate).TotalDays));
        var daysLeft = Math.Clamp((int)Math.Ceiling((l.EndDate - now).TotalDays), 1, termDays);
        var amount = Math.Round(l.PricePerSeatTtc * extra * daysLeft / termDays, 0, MidpointRounding.AwayFromZero);
        var students = l.StudentSeats + extra;
        return new SeatsQuote(extra, students, Math.Max(l.TeacherSeats, LicensePolicy.TeacherSeatsFor(students)),
            l.PricePerSeatTtc, daysLeft, termDays, amount, l.EndDate);
    }

    /// <summary>Devis d'un ajout de <paramref name="extra"/> sièges élèves à la licence payée en cours.</summary>
    public async Task<SeatsQuote> QuoteSeatsAsync(int institutionId, int extra, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return SeatsQuoteFor(await PaidLicenseAsync(institutionId, now, ct), extra, now);
    }

    /// <summary>
    /// Ajoute des sièges élèves à la licence payée en cours, payés au prorata par le portefeuille de l'établissement ;
    /// les sièges enseignants suivent (un pour 15 élèves) ; la fin de licence ne change pas ; les élèves et enseignants
    /// en attente d'un siège en reçoivent un.
    /// </summary>
    public async Task<(InstitutionLicense License, SeatsQuote Quote)> AddSeatsAsync(int actingUserId, int institutionId, int extra, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var l = await PaidLicenseAsync(institutionId, now, ct);
        var q = SeatsQuoteFor(l, extra, now);
        var holder = await HolderAsync(institutionId, actingUserId);
        try
        {
            await _wallet.RunLockedAsync(holder, async () =>
            {
                if (q.AmountDueTtc > 0)
                    await _wallet.DebitAsync(new WalletEntry(holder, WalletEntryTypes.InstitutionLicensePayment, q.AmountDueTtc,
                        $"{SeatsKeyPrefix}{l.Id}:{now:yyyyMMddHHmmssfff}", $"Ajout de {extra} sièges à la licence WinPlus",
                        "InstitutionLicense", l.Id, CreatedByUserId: actingUserId, OwnerType: WalletOwnerTypes.Institution));
                l.StudentSeats = q.StudentSeats;
                l.TeacherSeats = q.TeacherSeats;
                if (!l.IsNegotiated) l.Tier = LicensePolicy.TierFor(l.StudentSeats);
                l.TotalPriceTtc += q.AmountDueTtc;
                l.AiBudgetTokens += AiBudget(extra, l.Term) * q.DaysLeft / q.TermDays;
                l.UpdatedAt = now;
                await _db.SaveChangesAsync(ct);
                return true;
            });
        }
        catch (InsufficientWalletBalanceException ex)
        {
            throw new LicenseException(ex.Message, 402);
        }
        await AutoAssignAllAsync(l, ct);
        _entitlements.Invalidate();
        return (l, q);
    }

    /// <summary>
    /// Résiliation (ou reprise) de la licence payée en cours : résiliée, elle va jusqu'à sa date de fin, sièges compris,
    /// puis prend fin sans renouvellement ni débit (voir <see cref="RenewDueAsync"/>).
    /// </summary>
    public async Task<InstitutionLicense> SetCancelAtPeriodEndAsync(int institutionId, bool cancel, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var l = await CurrentAsync(institutionId, now, ct) ?? throw new LicenseException("Aucune licence en cours.", 404);
        if (l.Status == LicenseStatuses.Trialing)
            throw new LicenseException("Une licence d'essai prend fin d'elle-même : rien à résilier.", 409);
        l.CancelAtPeriodEnd = cancel;
        l.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return l;
    }

    /// <summary>
    /// Libère les sièges d'un utilisateur dans les licences de l'établissement (fin d'affiliation d'un enseignant,
    /// refus du rattachement d'un élève) : la place revient à l'établissement.
    /// </summary>
    public async Task<int> ReleaseUserSeatsAsync(int institutionId, string kind, int userId, CancellationToken ct = default)
    {
        var seats = await _db.Set<InstitutionSeat>()
            .Where(s => s.UserId == userId && s.Kind == kind && s.ReleasedAt == null && s.License!.InstitutionId == institutionId)
            .ToListAsync(ct);
        if (seats.Count == 0) return 0;
        var now = DateTime.UtcNow;
        foreach (var seat in seats) seat.ReleasedAt = now;
        await _db.SaveChangesAsync(ct);
        _entitlements.Invalidate();
        return seats.Count;
    }

    /// <summary>Reçus des paiements de licence de l'établissement (achats, renouvellements, ajouts de sièges), du plus récent.</summary>
    public async Task<List<LicenseReceipt>> ReceiptsAsync(int institutionId, CancellationToken ct = default)
    {
        var licenses = await _db.Set<InstitutionLicense>().AsNoTracking().Where(l => l.InstitutionId == institutionId)
            .Select(l => new { l.Id, l.PublicId, l.StartDate, l.EndDate, l.Term }).ToListAsync(ct);
        if (licenses.Count == 0) return new List<LicenseReceipt>();
        var ids = licenses.Select(l => l.Id).ToList();
        var byId = licenses.ToDictionary(l => l.Id);
        var rows = await _db.WalletTransactions.AsNoTracking()
            .Where(t => t.EntryType == WalletEntryTypes.InstitutionLicensePayment && t.SourceType == "InstitutionLicense"
                        && t.SourceId != null && ids.Contains(t.SourceId.Value))
            .OrderByDescending(t => t.OccurredAt).ThenByDescending(t => t.Id)
            .ToListAsync(ct);
        return rows.Select(t =>
        {
            var l = byId[t.SourceId!.Value];
            string kind;
            DateTime start, end;
            if (t.IdempotencyKey.StartsWith(SeatsKeyPrefix))
            {
                // Ajout de sièges : du paiement à la fin de la période en cours à ce moment-là.
                kind = LicenseReceiptKinds.Seats;
                start = t.OccurredAt;
                end = t.OccurredAt <= l.EndDate && t.OccurredAt >= l.StartDate ? l.EndDate
                    : l.Term == LicenseTerms.Quarter ? t.OccurredAt.AddMonths(3) : LicensePolicy.EndFor(LicenseTerms.SchoolYear, t.OccurredAt);
            }
            else
            {
                // Achat (clé « institution_license:{id}:{début} ») ou renouvellement (clé « …:{fin précédente} ») :
                // la date de la clé est le début de la période payée.
                var renewal = t.Description.StartsWith("Renouvellement");
                kind = renewal ? LicenseReceiptKinds.Renewal : LicenseReceiptKinds.Purchase;
                var tail = t.IdempotencyKey.Split(':').LastOrDefault() ?? "";
                start = DateTime.TryParseExact(tail, "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
                    ? d : t.OccurredAt;
                // Période en cours (licence négociée comprise) : sa vraie date de fin ; périodes passées : recalculées.
                end = start.Date == l.StartDate.Date ? l.EndDate
                    : l.Term == LicenseTerms.Quarter ? start.AddMonths(3)
                    : LicensePolicy.EndFor(LicenseTerms.SchoolYear, renewal ? start.AddDays(1) : start);
            }
            return new LicenseReceipt(t.Id, $"WP-LIC-{t.OccurredAt:yyyy}-{t.Id:D6}", t.OccurredAt, Math.Abs(t.Amount), kind,
                t.Description, l.Id, l.PublicId, start, end, t.Status);
        }).ToList();
    }

    // ── Budget WinAI de l'établissement ─────────────────────────────────────

    public const string AiSourcePrefix = "inst:";

    public async Task<(long Budget, long Used)> AiBudgetAsync(int institutionId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var license = await CurrentAsync(institutionId, now, ct);
        if (license == null) return (0, 0);
        var userIds = await _db.Users.AsNoTracking().Where(u => u.InstitutionId == institutionId && u.Role == "institution").Select(u => u.Id).ToListAsync(ct);
        var used = await _db.AiTokenUsages.AsNoTracking()
            .Where(u => userIds.Contains(u.UserId) && u.Source.StartsWith(AiSourcePrefix) && u.CreatedAt >= license.StartDate)
            .SumAsync(u => (long?)u.TokensCharged, ct) ?? 0;
        return (license.AiBudgetTokens, used);
    }

    /// <summary>Inscrit le coût réel d'une fonction IA de l'établissement sur son budget.</summary>
    public async Task RecordAiUsageAsync(int userId, string feature, int tokens, CancellationToken ct = default)
    {
        if (tokens <= 0) return;
        var source = (AiSourcePrefix + feature);
        _db.AiTokenUsages.Add(new AiTokenUsage
        {
            UserId = userId, ClientMessageId = Guid.NewGuid().ToString("N"), TokensCharged = tokens, IsFinalized = true,
            Source = source.Length > 20 ? source[..20] : source, CreatedAt = DateTime.UtcNow, FinalizedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(ct);
    }

    // ── Renouvellement ──────────────────────────────────────────────────────

    private void Notify(int userId, string title, string message, int licenseId) =>
        _db.Notifications.Add(new Notification
        {
            UserId = userId, Title = title, Message = message, Type = "Subscription",
            RelatedEntityType = "InstitutionLicense", RelatedEntityId = licenseId, CreatedAt = DateTime.UtcNow, User = null!,
        });

    private async Task NotifyInstitutionAsync(int institutionId, string title, string message, int licenseId, CancellationToken ct)
    {
        var ids = await _db.Users.AsNoTracking().Where(u => u.InstitutionId == institutionId && u.Role == "institution" && !u.IsDeleted)
            .Select(u => u.Id).ToListAsync(ct);
        foreach (var id in ids) Notify(id, title, message, licenseId);
    }

    /// <summary>
    /// Préavis de 30 jours, renouvellement par le portefeuille de
    /// l'établissement (mêmes sièges ; prix du palier, ou prix négocié
    /// conservé), 3 jours de grâce puis expiration ; fin des essais.
    /// </summary>
    public async Task<(int Renewed, int InGrace, int Expired)> RenewDueAsync(DateTime now, CancellationToken ct = default)
    {
        int renewed = 0, grace = 0, expired = 0;
        var licenses = await _db.Set<InstitutionLicense>()
            .Where(l => l.Status == LicenseStatuses.Active || l.Status == LicenseStatuses.Trialing || l.Status == LicenseStatuses.PastDue)
            .ToListAsync(ct);
        foreach (var l in licenses)
        {
            if (l.EndDate > now)
            {
                if (l.Status == LicenseStatuses.Active && l.EndDate <= now.AddDays(LicensePolicy.RenewalNoticeDays) && l.RenewalNoticeSentAt == null)
                {
                    l.RenewalNoticeSentAt = now;
                    await NotifyInstitutionAsync(l.InstitutionId, "Licence WinPlus : échéance dans 30 jours",
                        l.AutoRenew
                            ? $"Votre licence sera renouvelée le {l.EndDate:dd/MM/yyyy} avec le solde de l'établissement ({l.TotalPriceTtc:0} XAF environ). Vérifiez votre solde."
                            : $"Votre licence prend fin le {l.EndDate:dd/MM/yyyy}. Renouvelez-la pour garder les sièges de vos élèves et enseignants.", l.Id, ct);
                }
                continue;
            }
            if (l.Status == LicenseStatuses.PastDue && l.GraceUntil is DateTime gu && gu <= now)
            {
                l.Status = LicenseStatuses.Expired;
                await NotifyInstitutionAsync(l.InstitutionId, "Licence WinPlus expirée", "Le renouvellement n'a pas pu être payé : la licence a pris fin.", l.Id, ct);
                expired++;
                continue;
            }
            if (l.Status == LicenseStatuses.Trialing || !l.AutoRenew || l.CancelAtPeriodEnd)
            {
                l.Status = l.CancelAtPeriodEnd ? LicenseStatuses.Cancelled : LicenseStatuses.Expired;
                await NotifyInstitutionAsync(l.InstitutionId, "Licence WinPlus terminée", "Votre licence a pris fin. Souscrivez une licence pour rétablir les sièges.", l.Id, ct);
                expired++;
                continue;
            }
            var holder = await _db.Institutions.Where(i => i.Id == l.InstitutionId).Select(i => i.WalletOwnerUserId).FirstOrDefaultAsync(ct);
            var perSeat = l.IsNegotiated ? l.PricePerSeatTtc
                : LicensePolicy.PricePerSeatFor(l.Term, LicensePolicy.YearlyPricePerSeat(l.StudentSeats, await ModeAsync(l.InstitutionId, ct), Pricing));
            var amount = perSeat * l.StudentSeats;
            var newEnd = l.Term == LicenseTerms.Quarter ? l.EndDate.AddMonths(3) : LicensePolicy.EndFor(LicenseTerms.SchoolYear, l.EndDate.AddDays(1));
            try
            {
                if (holder is not int h) throw new InsufficientWalletBalanceException(0, amount);
                await _wallet.RunLockedAsync(h, async () =>
                {
                    if (amount > 0)
                        await _wallet.DebitAsync(new WalletEntry(h, WalletEntryTypes.InstitutionLicensePayment, amount,
                            $"institution_license:{l.Id}:{l.EndDate:yyyyMMdd}", $"Renouvellement licence WinPlus ({l.StudentSeats} élèves)",
                            "InstitutionLicense", l.Id, OwnerType: WalletOwnerTypes.Institution));
                    return true;
                });
                l.StartDate = l.EndDate;
                l.EndDate = newEnd;
                l.PricePerSeatTtc = perSeat;
                l.TotalPriceTtc = amount;
                l.Status = LicenseStatuses.Active;
                l.GraceUntil = null;
                l.RenewalNoticeSentAt = null;
                l.AiBudgetTokens = AiBudget(l.StudentSeats, l.Term);
                await NotifyInstitutionAsync(l.InstitutionId, "Licence WinPlus renouvelée", $"Licence renouvelée jusqu'au {newEnd:dd/MM/yyyy} : {amount:0} XAF débités.", l.Id, ct);
                renewed++;
            }
            catch (InsufficientWalletBalanceException)
            {
                if (l.Status != LicenseStatuses.PastDue)
                {
                    l.Status = LicenseStatuses.PastDue;
                    l.GraceUntil = l.EndDate.AddDays(LicensePolicy.GraceDays);
                    await NotifyInstitutionAsync(l.InstitutionId, "Renouvellement de licence en attente",
                        $"Le solde de l'établissement ne couvre pas le renouvellement ({amount:0} XAF). Les sièges restent actifs jusqu'au {l.GraceUntil:dd/MM/yyyy} : rechargez le portefeuille.", l.Id, ct);
                }
                grace++;
            }
            l.UpdatedAt = now;
        }
        await _db.SaveChangesAsync(ct);
        if (renewed + grace + expired > 0) _entitlements.Invalidate();
        return (renewed, grace, expired);
    }
}

/// <summary>
/// Donateur de droits « siège de licence » (étude 2.3, décision 18.21) :
///   - élève titulaire d'un siège (rattachement accepté) : catalogue, plan
///     d'étude, session guidée, Exam Coach, bonus WinAI de 400 000 tokens ;
///   - enseignant titulaire d'un siège (affiliation acceptée) : droits de
///     classe du plan Pro, génération de quiz, correction assistée, référence
///     WinAI d'au moins 1 000 000 tokens, et part du plan Pro (75 %) si son
///     plan personnel est inférieur.
/// </summary>
public class LicenseEntitlementDonor : IEntitlementDonor
{
    public async Task<EntitlementDonation?> DonateAsync(ApplicationDbContext db, int userId, string role, DateTime now, CancellationToken ct)
    {
        var kind = role == "teacher" ? SeatKinds.Teacher : role == "student" ? SeatKinds.Student : null;
        if (kind == null) return null;
        var seat = await db.Set<InstitutionSeat>().AsNoTracking()
            .Where(s => s.UserId == userId && s.Kind == kind && s.ReleasedAt == null)
            .Select(s => new { s.LicenseId, s.License!.InstitutionId, s.License.Status, s.License.StartDate, s.License.EndDate, s.License.GraceUntil })
            .ToListAsync(ct);
        foreach (var s in seat)
        {
            var inForce = ((s.Status == LicenseStatuses.Active || s.Status == LicenseStatuses.Trialing) && s.StartDate <= now && s.EndDate > now)
                          || (s.Status == LicenseStatuses.PastDue && s.GraceUntil > now);
            if (!inForce) continue;
            var stillLinked = kind == SeatKinds.Student
                ? await db.InstitutionStudents.AsNoTracking().AnyAsync(x => x.InstitutionId == s.InstitutionId && x.StudentId == userId && x.IsActive
                                                                          && x.ConfirmationStatus == InstitutionAttachmentStatuses.Accepted, ct)
                : await db.InstitutionTeacherLinks.AsNoTracking().AnyAsync(x => x.InstitutionId == s.InstitutionId && x.TeacherId == userId && x.Status == "accepted", ct);
            if (!stillLinked) continue;
            var label = $"Siège de licence de l'établissement {s.InstitutionId}";
            if (kind == SeatKinds.Student)
                return new EntitlementDonation("license", label, s.LicenseId, new Dictionary<string, string>
                {
                    [EntitlementCatalog.CatalogAccess] = "true",
                    [EntitlementCatalog.AiStudyPlan] = "true",
                    [EntitlementCatalog.AiStudySession] = "true",
                    [EntitlementCatalog.AiExamCoach] = "true",
                }, BonusTokens: LicensePolicy.StudentBonusTokens);
            return new EntitlementDonation("license", label, s.LicenseId, new Dictionary<string, string>
            {
                [EntitlementCatalog.TeacherMaxClasses] = "10",
                [EntitlementCatalog.TeacherMaxStudentsPerClass] = "100",
                [EntitlementCatalog.AiQuizGeneration] = "true",
                [EntitlementCatalog.AiCorrectionAssist] = "true",
                [EntitlementCatalog.TeacherRevenueShare] = LicensePolicy.TeacherSeatRevenueSharePercent.ToString(),
            }, ReferenceTokensFloor: LicensePolicy.TeacherReferenceTokens);
        }
        return null;
    }
}
