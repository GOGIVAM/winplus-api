using System.Data;
using System.Text.Json;
using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Backend.Utils;

namespace Backend.Services;

/// <summary>
/// Réservation de séances de cours particulier (Module 6). Ferme réellement
/// le calendrier d'un répétiteur une fois son plafond hebdomadaire atteint 
/// contrairement à <see cref="TutorProfileService.UpdateAvailabilityAsync"/>
/// qui ne plafonne que la grille de créneaux *déclarés*, ce service compte
/// les réservations *effectives* de la semaine (US-ELV-01, US-PRO-08).
/// </summary>
public class TutorBookingService : ITutorBookingService
{
    private static readonly string[] ActiveStatuses = { "pending_payment", "pending_tutor_approval", "confirmed" };
    private static readonly string[] AllowedModes = { "online", "student_home", "tutor_home", "neutral_place" };
    private const string ReferencePrefix = "TBK";
    private static readonly JsonSerializerOptions QuoteJson = new(JsonSerializerDefaults.Web);

    private readonly ApplicationDbContext _context;
    private readonly INotchPayService _notchPay;
    private readonly INtfyService _ntfy;
    private readonly ILogger<TutorBookingService> _logger;
    private readonly IWalletService _wallet;
    private readonly ITutorRefundService _refunds;
    private readonly Backend.Services.Marketing.IConversionTracker? _conversions;

    /// <summary>
    /// Délai de contestation (17.8, défaut 24 h) et taux de frais NotchPay
    /// (17.9) : voir <see cref="TutorPolicySettings"/>.
    /// </summary>
    private readonly TutorPolicySettings _policy;

    /// <summary>
    /// Borne haute d'une séance unique (lot 9.1). Le suivi 17.2 limite déjà la
    /// durée à la plage libre en continu ; cette borne de sécurité évite
    /// qu'une plage déclarée « 08:00-20:00 » permette une séance de 12 h par
    /// erreur. Réglable par <c>TutorBooking:MaxSessionMinutes</c> (défaut 360,
    /// soit 6 h, ramené à un multiple de 30 entre 30 et 720).
    /// </summary>
    private readonly int _maxSessionMinutes;
    public const int DefaultMaxSessionMinutes = 360;

    /// <summary>Contrôles payeur / participants (lot 9.3).</summary>
    private readonly TutorBookingPartyResolver _parties;

    public TutorBookingService(ApplicationDbContext context, INotchPayService notchPay, INtfyService ntfy, ILogger<TutorBookingService> logger, IWalletService wallet, IConfiguration configuration, ITutorRefundService refunds, IPlatformSettings? platformSettings = null,
        Backend.Services.Marketing.IConversionTracker? conversions = null)
    {
        _wallet = wallet;
        _conversions = conversions;
        _refunds = refunds;
        _parties = new TutorBookingPartyResolver(context);
        _policy = TutorPolicySettings.From(configuration, platformSettings);
        _context = context;
        _notchPay = notchPay;
        _ntfy = ntfy;
        _logger = logger;
        _maxSessionMinutes = MaxSessionMinutesFrom(configuration);
    }

    private IQueryable<TutorProfile> ProfilesWithPricing() => _context.TutorProfiles
        .Include(p => p.AvailabilitySlots)
        .Include(p => p.User)
        .Include(p => p.Subjects)
        .Include(p => p.Rates)
        .Include(p => p.RateModifiers)
        .Include(p => p.DurationDiscounts)
        .Include(p => p.GroupDiscounts);

    /// <summary>Réservation avec tout ce que l'affichage et les contrôles d'accès lisent (lot 9.3 : participants, payeur, groupe).</summary>
    private IQueryable<TutorBooking> BookingsWithDetails() => _context.TutorBookings
        .Include(b => b.TutorProfile).ThenInclude(p => p!.User)
        .Include(b => b.Topics)
        .Include(b => b.Student)
        .Include(b => b.Participants).ThenInclude(p => p.Student)
        .Include(b => b.Payer)
        .Include(b => b.StudyGroup);

    /// <summary>Institution du compte s'il s'agit d'un compte institution (lot 9.3), sinon null.</summary>
    private async Task<int?> ViewerInstitutionAsync(int userId) =>
        await _context.Users.AsNoTracking()
            .Where(u => u.Id == userId && u.Role == "institution")
            .Select(u => u.InstitutionId)
            .FirstOrDefaultAsync();

    /// <summary>
    /// Côté payeur (lot 9.3) : le portefeuille payeur, le compte qui a réservé,
    /// ou tout compte de l'institution payeuse. Avant le 9.3, l'élève.
    /// </summary>
    private static bool IsPayerSide(TutorBooking b, int userId, int? viewerInstitutionId) =>
        (b.PayerUserId ?? b.StudentUserId) == userId
        || b.BookedByUserId == userId
        || (viewerInstitutionId != null && b.PayerInstitutionId == viewerInstitutionId);

    private static bool IsParticipant(TutorBooking b, int userId) =>
        b.StudentUserId == userId || b.Participants.Any(p => p.StudentUserId == userId);

    private static IEnumerable<int> ParticipantIds(TutorBooking b) =>
        b.Participants.Count > 0 ? b.Participants.Select(p => p.StudentUserId) : new[] { b.StudentUserId };

    /// <summary>
    /// Contrôles communs au devis et à la réservation, hors chevauchement (lu
    /// séparément, dans la transaction Serializable pour la réservation) :
    /// profil actif, tranches de 30 min, durée bornée, séance contenue dans une
    /// plage de disponibilité continue, préavis respecté. Renvoie la matière
    /// retenue (canonique, telle que déclarée par le répétiteur).
    /// </summary>
    private string? ValidateRequestedSession(TutorProfile tutorProfile, DateOnly date, TimeSpan start, int durationMinutes, string? subject) =>
        ValidateSession(tutorProfile, date, start, durationMinutes, subject, _maxSessionMinutes);

    /// <summary>Durée maximale d'une séance selon la configuration (TutorBooking:MaxSessionMinutes).</summary>
    public static int MaxSessionMinutesFrom(IConfiguration configuration)
    {
        var configured = configuration.GetValue<int?>("TutorBooking:MaxSessionMinutes") ?? DefaultMaxSessionMinutes;
        return Math.Clamp(configured / TutorPricing.SliceMinutes * TutorPricing.SliceMinutes, TutorPricing.SliceMinutes, 720);
    }

    /// <summary>
    /// Contrôles d'une séance hors chevauchement, partagés avec l'engagement
    /// mensuel (lot 9.4) : une seule source pour les règles d'agenda.
    /// </summary>
    public static string? ValidateSession(TutorProfile tutorProfile, DateOnly date, TimeSpan start, int durationMinutes, string? subject, int maxSessionMinutes)
    {
        var _maxSessionMinutes = maxSessionMinutes;
        if (!tutorProfile.IsActive)
            throw new InvalidOperationException("Ce tuteur n'est pas actif pour l'instant.");
        if (tutorProfile.IsOnVacation)
            throw new InvalidOperationException("Ce tuteur a suspendu ses réservations (vacances).");

        if (!TutorPricing.IsAlignedOnSlice(start))
            throw new InvalidOperationException("Une séance commence à l'heure pile ou à la demie (tranches de 30 min).");
        if (durationMinutes < TutorPricing.SliceMinutes || durationMinutes % TutorPricing.SliceMinutes != 0)
            throw new InvalidOperationException("La durée d'une séance doit être un multiple de 30 minutes (30 minutes minimum).");
        if (durationMinutes > _maxSessionMinutes)
            throw new InvalidOperationException($"Une séance ne peut pas dépasser {_maxSessionMinutes / 60.0:0.#} h.");

        var end = start + TimeSpan.FromMinutes(durationMinutes);
        var inRange = TutorPricing.MergedRanges(tutorProfile.AvailabilitySlots, (int)date.DayOfWeek)
            .Any(r => r.Start <= start && r.End >= end);
        if (!inRange)
            throw new InvalidOperationException("Ce créneau ne correspond à aucune disponibilité déclarée par le tuteur.");

        var sessionStartUtc = date.ToDateTime(TimeOnly.FromTimeSpan(start), DateTimeKind.Utc);
        if (sessionStartUtc < DateTime.UtcNow.AddHours(tutorProfile.NoticeHours))
            throw new InvalidOperationException($"Ce tuteur demande un préavis minimum de {tutorProfile.NoticeHours} heures.");

        if (string.IsNullOrWhiteSpace(subject))
            return null;
        var canonical = tutorProfile.Subjects
            .FirstOrDefault(s => string.Equals(s.Subject.Trim(), subject.Trim(), StringComparison.OrdinalIgnoreCase))?.Subject;
        return canonical ?? throw new InvalidOperationException("Ce tuteur n'enseigne pas cette matière.");
    }

    public async Task<TutorPriceQuoteDto> GetQuoteAsync(TutorPriceQuoteRequestDto request)
    {
        var mode = AllowedModes.Contains(request.Mode) ? request.Mode : "online";
        if (!TimeSpan.TryParse(request.StartTime, out var start))
            throw new InvalidOperationException("Heure de début invalide.");
        // Endpoint anonyme : la borne de durée est vérifiée avant tout calcul,
        // pour qu'une durée démesurée ne fasse pas boucler le découpage en tranches.
        if (request.DurationMinutes > _maxSessionMinutes)
            throw new InvalidOperationException($"Une séance ne peut pas dépasser {_maxSessionMinutes / 60.0:0.#} h.");
        if (request.ParticipantCount < 1 || request.ParticipantCount > TutorPricing.MaxGroupSizeCap)
            throw new InvalidOperationException($"Une séance compte de 1 à {TutorPricing.MaxGroupSizeCap} élèves.");

        var tutorProfile = await ProfilesWithPricing().AsNoTracking()
            .FirstOrDefaultAsync(p => p.UserId == request.TutorUserId)
            ?? throw new InvalidOperationException("Ce tuteur n'existe pas.");

        // Lot 9.5 (17.11) : pas de devis présentiel avec un tuteur non vérifié
        // ou dont le présentiel est suspendu ; l'en ligne reste chiffrable.
        TutorInPersonPolicy.EnsureModeAllowed(tutorProfile, mode);

        // Le prix se calcule même si le créneau n'est plus libre, pour que
        // l'élève voie le tarif ; la disponibilité est signalée à part.
        var subject = string.IsNullOrWhiteSpace(request.Subject) ? tutorProfile.Subjects.FirstOrDefault()?.Subject : request.Subject;
        string? unavailable = null;
        try
        {
            subject = ValidateRequestedSession(tutorProfile, request.SessionDate, start, request.DurationMinutes, subject) ?? subject;
            var end = start + TimeSpan.FromMinutes(request.DurationMinutes);
            var conflict = await _context.TutorBookings.AsNoTracking().AnyAsync(b =>
                b.TutorProfileId == tutorProfile.Id && b.SessionDate == request.SessionDate &&
                ActiveStatuses.Contains(b.Status) && b.StartTime < end && b.EndTime > start);
            if (conflict) unavailable = "Ce créneau est déjà réservé (en ligne ou en présentiel) : choisis-en un autre.";
        }
        catch (InvalidOperationException ex) when (ex.Message != "Ce tuteur n'enseigne pas cette matière.")
        {
            unavailable = ex.Message;
        }

        var quote = TutorPricing.Compute(TutorPricing.Grid.FromProfile(tutorProfile), request.SessionDate, start, request.DurationMinutes, mode, subject, request.ParticipantCount);
        if (request.IsTrial == true)
        {
            TutorTrial.EnsureOffered(tutorProfile, request.ParticipantCount, request.DurationMinutes);
            TutorTrial.Apply(quote, tutorProfile.TrialSessionPriceXaf);
        }
        quote.IsAvailable = unavailable == null;
        quote.UnavailableReason = unavailable;
        return quote;
    }

    public async Task<TutorBookingCreatedResponseDto> CreateBookingAsync(int actingUserId, CreateTutorBookingRequestDto request)
    {
        var mode = AllowedModes.Contains(request.Mode) ? request.Mode : "online";
        if (!TimeSpan.TryParse(request.StartTime, out var start))
            throw new InvalidOperationException("Heure de début invalide.");

        // Lot 9.1 : durée explicite (multiple de 30 min). Les anciens clients
        // envoient encore début + fin : la durée en est déduite.
        int durationMinutes;
        if (request.DurationMinutes is int d)
            durationMinutes = d;
        else if (TimeSpan.TryParse(request.EndTime, out var legacyEnd) && legacyEnd > start)
            durationMinutes = (int)(legacyEnd - start).TotalMinutes;
        else
            throw new InvalidOperationException("L'heure de fin doit être après l'heure de début.");
        var end = start + TimeSpan.FromMinutes(durationMinutes);

        var tutorProfile = await ProfilesWithPricing()
            .FirstOrDefaultAsync(p => p.UserId == request.TutorUserId)
            ?? throw new InvalidOperationException("Ce tuteur n'existe pas.");

        // Lot 9.5 (17.11) : réservation présentielle refusée avec un tuteur non
        // vérifié ou suspendu (relu ici, côté serveur, quel que soit le client).
        TutorInPersonPolicy.EnsureModeAllowed(tutorProfile, mode);

        var subject = ValidateRequestedSession(tutorProfile, request.SessionDate, start, durationMinutes, request.Subject)
            ?? tutorProfile.Subjects.FirstOrDefault()?.Subject;

        // Lot 9.3 (17.4) : payeur et participants vérifiés côté serveur (rôle
        // réel du compte, liens parent/institution/groupe en base). Jamais
        // d'élève ajouté sans lien vérifié avec le payeur.
        var parties = await _parties.ResolveAsync(actingUserId, request.PayerType, request.ParticipantUserIds,
            request.StudyGroupId, request.TutorAssignmentId, tutorProfile.Id);

        // Prix toujours recalculé ici, jamais repris du client (17.3), pour le
        // nombre réel de participants (prix de groupe 9.3).
        var quote = TutorPricing.Compute(TutorPricing.Grid.FromProfile(tutorProfile), request.SessionDate, start, durationMinutes, mode, subject, parties.ParticipantIds.Count);

        // T7 : séance d'essai, première rencontre seulement (élève et payeur).
        var isTrial = request.IsTrial == true;
        if (isTrial)
        {
            TutorTrial.EnsureOffered(tutorProfile, parties.ParticipantIds.Count, durationMinutes);
            if (await TutorTrial.HasHistoryAsync(_context, tutorProfile.Id, parties.ParticipantIds, parties.PayerUserId))
                throw new TutorBookingRuleException("essai_non_disponible",
                    "La séance d'essai est réservée à une première rencontre : une séance a déjà été réservée avec ce tuteur.");
            TutorTrial.Apply(quote, tutorProfile.TrialSessionPriceXaf);
        }
        // T8 : lieu de la séance en présentiel.
        var (locationAddress, locationNote) = TutorSessionLocation.Resolve(tutorProfile, mode, request.LocationAddress, request.LocationNote);

        var price = quote.TotalXaf;
        // Essai gratuit : rien à payer, la demande part directement au tuteur.
        var isFree = isTrial && price <= 0;
        var topics = TutorPricing.SanitizeTopics(request.Topics);

        // Lot 9.2 (17.6) : Mobile Money (flux NotchPay inchangé) ou solde du
        // portefeuille du payeur. Lot 9.3 : le payeur est l'élève, le parent
        // (portefeuille parent : dotation puis recharges), le titulaire du
        // portefeuille institution, ou le membre du groupe qui réserve.
        var payByWallet = !isFree && TutorPaymentMethods.IsWallet(request.PaymentMethod);
        var payerUserId = parties.PayerUserId;
        if (isFree)
        {
            // Aucun paiement : ni solde ni numéro Mobile Money exigés.
        }
        else if (payByWallet)
        {
            if (price <= 0)
                throw new InvalidOperationException("Montant de séance invalide.");
            // Contrôle anticipé pour un message clair ; le contrôle qui fait foi
            // est le débit sous verrou, dans la transaction ci-dessous.
            var available = await _wallet.GetAvailableAsync(payerUserId);
            if (available < price)
                throw new InsufficientWalletBalanceException(Math.Max(0, available), price);
        }
        else if (string.IsNullOrWhiteSpace(request.Phone))
        {
            throw new InvalidOperationException("Indique ton numéro Mobile Money.");
        }

        var booking = new TutorBooking
        {
            TutorProfileId = tutorProfile.Id,
            // Élève principal = premier participant (avis, historique élève, anciens clients).
            StudentUserId = parties.ParticipantIds[0],
            PayerType = parties.PayerType,
            BookedByUserId = parties.BookedByUserId,
            PayerInstitutionId = parties.InstitutionId,
            StudyGroupId = parties.StudyGroupId,
            ParticipantCount = parties.ParticipantIds.Count,
            TutorAssignmentId = parties.AssignmentId,
            ObjectType = TutorBookingObjectTypes.SingleSession,
            Participants = parties.ParticipantIds.Select(id => new TutorBookingParticipant { StudentUserId = id }).ToList(),
            Subject = subject,
            SessionDate = request.SessionDate,
            StartTime = start,
            EndTime = end,
            Mode = mode,
            LocationAddress = locationAddress,
            LocationNote = locationNote,
            IsTrial = isTrial,
            PriceXaf = price,
            PriceBreakdownJson = JsonSerializer.Serialize(quote, QuoteJson),
            // Payé par solde (ou essai gratuit) : directement en attente du tuteur, comme un
            // paiement NotchPay confirmé (aucun frais d'encaissement).
            Status = payByWallet || isFree ? "pending_tutor_approval" : "pending_payment",
            PaymentStatus = payByWallet ? "completed" : isFree ? TutorTrial.NotRequiredPaymentStatus : "pending",
            PaymentMethod = payByWallet ? TutorPaymentMethods.Wallet : isFree ? TutorTrial.FreePaymentMethod : TutorPaymentMethods.MobileMoney,
            PaymentFeeXaf = payByWallet || isFree ? 0m : null,
            PayerUserId = payerUserId,
            PhoneNumber = payByWallet || isFree ? null : request.Phone,
            Topics = topics.Select(t => new TutorBookingTopic { Label = t }).ToList(),
        };

        // Vérifier le conflit puis insérer n'est pas atomique : sans protection,
        // deux élèves tapant "Réserver" sur le même créneau au même instant
        // passent tous les deux le contrôle avant que l'un des deux n'ait
        // encore écrit sa ligne, et les deux réservations sont créées. Une
        // transaction Serializable détecte cette collision au COMMIT (Postgres
        // lève 40001) plutôt que d'écrire silencieusement un double-booking.
        // Lot 9.1 : le test de chevauchement porte sur des intervalles
        // [début, fin[ quelconques (durées variables, multiples de 30 min) ;
        // deux séances qui se suivent (14:00-15:30 puis 15:30-16:00) ne se
        // chevauchent pas, deux séances qui se recouvrent même d'une tranche
        // sont refusées.
        await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            var conflict = await _context.TutorBookings.AnyAsync(b =>
                b.TutorProfileId == tutorProfile.Id && b.SessionDate == request.SessionDate &&
                ActiveStatuses.Contains(b.Status) && b.StartTime < end && b.EndTime > start);
            if (conflict)
                throw new InvalidOperationException("Ce créneau vient d'être réservé par un autre élève.");

            if (tutorProfile.MaxSessionsPerWeek is int max)
            {
                var weekCount = await CountActiveBookingsInWeekAsync(tutorProfile.Id, GetWeekStart(request.SessionDate));
                if (weekCount >= max)
                    throw new InvalidOperationException("Ce tuteur a atteint son nombre maximum de séances pour cette semaine. Choisis une autre semaine.");
            }

            _context.TutorBookings.Add(booking);
            await _context.SaveChangesAsync();

            // Paiement par solde atomique avec la réservation : le débit est
            // posé dans la même transaction Serializable, sous le verrou du
            // portefeuille du payeur (RunLockedAsync réutilise la transaction
            // en cours). Solde insuffisant → exception → rollback : ni débit
            // sans réservation, ni réservation sans débit.
            if (payByWallet)
            {
                var label = $"Cours particulier du {booking.SessionDate:dd/MM/yyyy} ({booking.StartTime:hh\\:mm}-{booking.EndTime:hh\\:mm})"
                            + (booking.ParticipantCount > 1 ? $", {booking.ParticipantCount} élèves" : "");
                if (parties.PayerType == TutorPayerTypes.Parent)
                {
                    // Portefeuille parent (Module 14) : dotation mensuelle
                    // encore valide d'abord, puis part permanente (recharges).
                    await _wallet.RunLockedAsync(payerUserId, async () =>
                    {
                        await _wallet.DebitParentWalletAsync(payerUserId, price, WalletService.TutoringPaymentKey(booking.Id), label, "TutorBooking", booking.Id);
                        return true;
                    });
                }
                else
                {
                    await _wallet.RunLockedAsync(payerUserId, () => _wallet.DebitAsync(new WalletEntry(
                        payerUserId, WalletEntryTypes.TutoringPayment, price, WalletService.TutoringPaymentKey(booking.Id),
                        label, "TutorBooking", booking.Id)));
                }
            }

            await tx.CommitAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "40001" })
        {
            throw new InvalidOperationException("Ce créneau vient d'être réservé par un autre élève.");
        }
        catch (PostgresException ex) when (ex.SqlState == "40001")
        {
            throw new InvalidOperationException("Ce créneau vient d'être réservé par un autre élève.");
        }

        if (payByWallet || isFree)
        {
            if (payByWallet) await SyncWalletAsync(booking.Id);
            await NotifyPaymentConfirmedAsync(booking);
            return new TutorBookingCreatedResponseDto { Booking = await MapToDtoAsync(booking) };
        }

        // Le compte qui réserve règle le paiement Mobile Money (parent,
        // institution ou élève) ; le remboursement éventuel ira au payeur.
        var student = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == actingUserId);
        var studentEmail = student?.Email ?? $"user{actingUserId}@winplus.cm";
        var studentName = $"{student?.FirstName} {student?.LastName}".Trim();
        if (string.IsNullOrWhiteSpace(studentName)) studentName = studentEmail.Split('@')[0];

        try
        {
            // Le web et le mobile n'envoient pas le numéro dans le même format
            // (avec ou sans indicatif 237)  on normalise ici plutôt que
            // d'imposer une convention aux deux front-ends.
            var e164Phone = PhoneNumbers.ToE164Digits(request.Phone!);
            var channel = PhoneNumbers.CameroonMobileMoneyChannel(e164Phone);
            var tutorName = $"{tutorProfile.User?.FirstName} {tutorProfile.User?.LastName}".Trim();
            var result = await _notchPay.InitiatePaymentAsync(
                e164Phone, price, booking.Id,
                $"WinPlus · Cours particulier avec {tutorName}", studentEmail, studentName, channel, ReferencePrefix);

            booking.NotchpayReference = result.Transaction?.Reference;
            // L'issue vient toujours de la notification ou de la vérification, montant comparé.
            booking.PaymentStatus = "pending";
            booking.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            return new TutorBookingCreatedResponseDto
            {
                Booking = await MapToDtoAsync(booking),
                NotchpayAuthorizationUrl = result.AuthorizationUrl,
            };
        }
        catch (Exception ex)
        {
            booking.PaymentStatus = "failed";
            booking.Status = "cancelled";
            booking.CancellationReason = "Échec de l'initiation du paiement.";
            booking.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            _logger.LogError(ex, "Échec initiation NotchPay pour réservation tuteur {BookingId}", booking.Id);

            // NotchPayService distingue déjà un rejet 4xx (numéro invalide,
            // opérateur non supporté…) d'une panne d'infra (5xx/réseau) via
            // le type d'exception. Auparavant les deux remontaient le même
            // message générique côté élève  impossible de savoir s'il fallait
            // corriger son numéro ou juste réessayer plus tard.
            if (ex is InvalidOperationException notchPayRejection)
                throw new InvalidOperationException(
                    $"Le paiement a été refusé par l'opérateur mobile money. Vérifie ton numéro et l'opérateur choisi. ({notchPayRejection.Message})");

            throw new InvalidOperationException("Le service de paiement est momentanément indisponible. Réessaie dans quelques minutes.");
        }
    }

    public async Task<TutorBookingDto> GetByIdAsync(int userId, int bookingId)
    {
        var booking = await BookingsWithDetails()
            .FirstOrDefaultAsync(b => b.Id == bookingId)
            ?? throw new InvalidOperationException("Réservation introuvable.");

        // Lot 9.3 : tuteur, participants, et côté payeur (parent, comptes de
        // l'institution payeuse, membre du groupe qui a réservé).
        var viewerInstitution = await ViewerInstitutionAsync(userId);
        if (booking.TutorProfile?.UserId != userId && !IsParticipant(booking, userId) && !IsPayerSide(booking, userId, viewerInstitution))
            throw new InvalidOperationException("Tu n'as pas accès à cette réservation.");

        return (await MapManyAsync(new List<TutorBooking> { booking }, userId, viewerInstitution))[0];
    }

    /// <summary>
    /// Réservations du compte connecté côté élève ou payeur (lot 9.3) : celles
    /// où il participe (un enfant voit les séances réservées pour lui par son
    /// parent), celles qu'il paie ou a réservées, et pour un compte
    /// institution toutes celles payées par son institution.
    /// </summary>
    public async Task<List<TutorBookingDto>> GetMyBookingsAsStudentAsync(int userId)
    {
        var viewerInstitution = await ViewerInstitutionAsync(userId);
        var bookings = await BookingsWithDetails()
            .Where(b => b.StudentUserId == userId
                     || b.Participants.Any(p => p.StudentUserId == userId)
                     || b.PayerUserId == userId
                     || b.BookedByUserId == userId
                     || (viewerInstitution != null && b.PayerInstitutionId == viewerInstitution))
            .OrderByDescending(b => b.SessionDate).ThenByDescending(b => b.StartTime)
            .ToListAsync();
        return await MapManyAsync(bookings, userId, viewerInstitution);
    }

    public async Task<List<TutorBookingDto>> GetMyBookingsAsTutorAsync(int tutorUserId)
    {
        var bookings = await BookingsWithDetails()
            .Where(b => b.TutorProfile!.UserId == tutorUserId)
            .OrderByDescending(b => b.SessionDate).ThenByDescending(b => b.StartTime)
            .ToListAsync();
        return await MapManyAsync(bookings, tutorUserId, null);
    }

    public async Task<TutorBookingDto> CancelBookingAsync(int userId, int bookingId, string? reason)
    {
        var booking = await BookingsWithDetails()
            .FirstOrDefaultAsync(b => b.Id == bookingId)
            ?? throw new InvalidOperationException("Réservation introuvable.");

        // Lot 9.3 : seul le côté payeur (il récupère l'argent) ou le tuteur
        // annule. Un participant qui n'a pas payé (enfant, membre du groupe)
        // demande l'annulation à celui qui a réservé.
        var isPayerSide = IsPayerSide(booking, userId, await ViewerInstitutionAsync(userId));
        var isTutor = booking.TutorProfile?.UserId == userId;
        if (!isPayerSide && !isTutor)
            throw new InvalidOperationException(IsParticipant(booking, userId)
                ? "Cette séance a été réservée et payée par quelqu'un d'autre : demande-lui de l'annuler."
                : "Tu ne peux pas annuler cette réservation.");
        var isStudent = isPayerSide;
        // Module 21 (décision §4.H) : un litige ouvert doit être tranché par
        // l'administrateur (Module 29) avant tout nouveau changement de
        // statut — sans cette garde, l'élève pouvait annuler une réservation
        // en litige, la rendant irrésolvable et invisible pour l'administrateur.
        if (booking.Status is "cancelled" or "completed" or "disputed" or "rejected" or "expired")
            throw new InvalidOperationException(booking.Status == "disputed"
                ? "Cette réservation est en litige : elle doit être tranchée par le support avant toute annulation."
                : "Cette réservation ne peut plus être annulée.");
        // Lot 9.4 : une séance d'engagement mensuel s'annule seule selon les
        // mêmes règles (politique du tuteur appliquée à son heure de début),
        // sauf tant que le paiement unique du mois n'est pas encaissé : c'est
        // alors l'engagement entier qui s'annule.
        if (booking.TutorEngagementId != null && booking.Status == "pending_payment")
            throw new InvalidOperationException("Le paiement de cet engagement mensuel est en cours : annule l'engagement entier.");
        if (booking.TutorEngagementId != null
            && booking.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(booking.StartTime), DateTimeKind.Utc) <= DateTime.UtcNow)
            throw new InvalidOperationException("Cette séance du mois a déjà commencé : elle reste due (conteste-la après coup si elle n'a pas eu lieu).");

        booking.Status = "cancelled";
        booking.CancelledByUserId = userId;
        booking.CancelledAt = DateTime.UtcNow;
        booking.CancellationReason = string.IsNullOrWhiteSpace(reason) ? null : reason;
        booking.UpdatedAt = DateTime.UtcNow;

        // Politique d'annulation (17.9) : appliquée seulement quand le payeur
        // annule un paiement encaissé (frais NotchPay déduits) ; une
        // annulation du tuteur est toujours remboursée intégralement, frais
        // retenus sur le tuteur. Remboursement crédité tout de suite au
        // portefeuille du payeur (TutorRefundService).
        var decision = await _refunds.RefundAsync(booking, isTutor ? TutorRefundCause.TutorCancelled : TutorRefundCause.PayerCancelled);
        await SyncWalletAsync(booking.Id);
        if (decision != null)
            await NotifyRefundAsync(booking, decision, new("annulée", "cancelled"));
        if (booking.TutorEngagementId is int engagementId)
            await TutorEngagementService.RefreshStatusAsync(_context, engagementId);

        // Lot 9.3 : le tuteur si le payeur annule ; le payeur et tous les
        // participants si le tuteur annule (participants prévenus dans les
        // deux cas : un enfant voit sa séance disparaître).
        var notified = new HashSet<int>(ParticipantIds(booking));
        if (isStudent && booking.TutorProfile?.UserId is int tutorId) notified.Add(tutorId);
        if (isTutor) notified.Add(booking.PayerUserId ?? booking.StudentUserId);
        notified.Remove(userId);
        foreach (var id in notified)
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{id}", new("Séance annulée", "Session cancelled"),
                new($"Une séance du {booking.SessionDate:dd/MM/yyyy} a été annulée.",
                    $"A session on {booking.SessionDate:dd/MM/yyyy} has been cancelled."), userId: id, type: "TutorBooking");

        return MapToDto(booking);
    }

    /// <summary>Prévient les participants (et le payeur s'il n'en fait pas partie) d'un événement de la séance (lot 9.3).</summary>
    private async Task NotifyParticipantsAndPayerAsync(TutorBooking booking, LocalizedText title, LocalizedText message, bool includePayer = true)
    {
        var ids = new HashSet<int>(ParticipantIds(booking));
        if (includePayer) ids.Add(booking.PayerUserId ?? booking.StudentUserId);
        // Lot 10.6 : chaque destinataire dans sa langue (User.Locale).
        foreach (var id in ids)
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{id}", title, message, userId: id, type: "TutorBooking");
    }

    /// <summary>Lot 9.4 : le tuteur accepte ou refuse l'engagement mensuel entier, jamais une de ses séances isolément.</summary>
    private static void EnsureNotMonthlyRequest(TutorBooking booking)
    {
        if (booking.TutorEngagementId != null)
            throw new InvalidOperationException("Cette séance fait partie d'un engagement mensuel : accepte ou refuse l'engagement entier.");
    }

    public async Task<TutorBookingDto> ConfirmBookingAsync(int tutorUserId, int bookingId)
    {
        var booking = await LoadForTutorActionAsync(tutorUserId, bookingId);
        EnsureNotMonthlyRequest(booking);
        if (booking.Status != "pending_tutor_approval")
            throw new InvalidOperationException("Cette demande n'est plus en attente.");

        // Lot 9.5 (17.17) : une demande présentielle ne peut pas être acceptée
        // par un tuteur au présentiel suspendu : refusée d'office et
        // remboursée intégralement, participants et payeur prévenus.
        if (TutorInPersonRequestCloser.MustClose(booking.TutorProfile, booking.Mode))
        {
            await new TutorInPersonRequestCloser(_context, _refunds, _ntfy, _logger).CloseBookingAsync(booking.Id);
            throw new InvalidOperationException("Ton présentiel est suspendu : cette demande présentielle ne peut pas être acceptée. Elle a été refusée et le payeur remboursé intégralement, sans frais pour toi.");
        }

        booking.Status = "confirmed";
        booking.ConfirmedAt = DateTime.UtcNow;
        booking.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        await NotifyParticipantsAndPayerAsync(booking, new("Séance confirmée !", "Session confirmed!"),
            new($"Le tuteur a accepté la séance du {booking.SessionDate:dd/MM/yyyy}.",
                $"The tutor has accepted the session on {booking.SessionDate:dd/MM/yyyy}."));
        return MapToDto(booking);
    }

    public async Task<TutorBookingDto> DeclineBookingAsync(int tutorUserId, int bookingId, string? reason)
    {
        var booking = await LoadForTutorActionAsync(tutorUserId, bookingId);
        EnsureNotMonthlyRequest(booking);
        if (booking.Status != "pending_tutor_approval")
            throw new InvalidOperationException("Cette demande n'est plus en attente.");

        booking.Status = "rejected";
        booking.CancellationReason = string.IsNullOrWhiteSpace(reason) ? "Refusée par le tuteur." : reason;
        booking.UpdatedAt = DateTime.UtcNow;
        var decision = await _refunds.RefundAsync(booking, TutorRefundCause.TutorDeclined);
        if (decision != null)
            await NotifyRefundAsync(booking, decision, new("refusée par le tuteur", "declined by the tutor"));
        return MapToDto(booking);
    }

    public async Task<TutorBookingDto> CompleteBookingAsync(int tutorUserId, int bookingId)
    {
        var booking = await LoadForTutorActionAsync(tutorUserId, bookingId);
        if (booking.Status != "confirmed")
            throw new InvalidOperationException("Seule une séance confirmée peut être marquée effectuée.");

        var sessionEndUtc = booking.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(booking.EndTime), DateTimeKind.Utc);
        if (DateTime.UtcNow < sessionEndUtc)
            throw new InvalidOperationException("Tu ne peux marquer cette séance effectuée qu'après son heure de fin prévue.");

        booking.Status = "completed";
        booking.CompletedAt = DateTime.UtcNow;
        booking.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        await NotifyParticipantsAndPayerAsync(booking, new("Comment s'est passée la séance ?", "How did the session go?"),
            new($"Laisse un avis pour ce tuteur. Tu as {_policy.DisputeWindowHours} h pour contester la séance si elle ne s'est pas bien passée ; ensuite le paiement est versé au tuteur.",
                $"Leave a review for this tutor. You have {_policy.DisputeWindowHours} h to dispute the session if it did not go well; after that, the payment is released to the tutor."));
        return MapToDto(booking);
    }

    public async Task<TutorBookingDto> DisputeBookingAsync(int studentUserId, int bookingId, string reason)
    {
        var booking = await BookingsWithDetails()
            .FirstOrDefaultAsync(b => b.Id == bookingId)
            ?? throw new InvalidOperationException("Réservation introuvable.");
        // Lot 9.3 : un participant (qui a suivi la séance) ou le côté payeur
        // (dont l'argent est en jeu) peut contester ; le remboursement éventuel
        // va toujours au payeur.
        if (!IsParticipant(booking, studentUserId) && !IsPayerSide(booking, studentUserId, await ViewerInstitutionAsync(studentUserId)))
            throw new InvalidOperationException("Cette réservation ne t'appartient pas.");
        if (booking.Status != "completed" || booking.CompletedAt == null)
            throw new InvalidOperationException("Cette séance ne peut pas être contestée.");
        if (DateTime.UtcNow > booking.CompletedAt.Value.Add(_policy.DisputeWindow))
            throw new InvalidOperationException($"La fenêtre de contestation de {_policy.DisputeWindowHours} h est dépassée.");

        booking.Status = "disputed";
        booking.DisputedAt = DateTime.UtcNow;
        booking.DisputeReason = reason;
        booking.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        var tutorUserId = booking.TutorProfile?.UserId;
        if (tutorUserId.HasValue)
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{tutorUserId.Value}", new("Séance contestée", "Session disputed"),
                new($"L'élève conteste la séance du {booking.SessionDate:dd/MM/yyyy}. Le support WinPlus va examiner le dossier.",
                    $"The student is disputing the session on {booking.SessionDate:dd/MM/yyyy}. WinPlus support will review the case."),
                priority: "high", userId: tutorUserId.Value, type: "TutorBooking");
        await _ntfy.PublishAdminAsync("Litige cours particulier",
            $"Réservation #{booking.Id} contestée par le compte #{studentUserId} (payeur {booking.PayerType ?? "student"} #{booking.PayerUserId ?? booking.StudentUserId}), motif : {reason}", tags: new[] { "warning" });

        return MapToDto(booking);
    }

    public async Task<List<TutorPendingBookingDto>> GetPendingRequestsAsync(int tutorUserId)
    {
        var bookings = await BookingsWithDetails()
            // Lot 9.4 : les séances d'un engagement mensuel sont proposées
            // ensemble, par les demandes d'engagement (TutorEngagementService).
            .Where(b => b.TutorProfile!.UserId == tutorUserId && b.Status == "pending_tutor_approval" && b.TutorEngagementId == null)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync();

        var now = DateTime.UtcNow;
        var dtos = await MapManyAsync(bookings, tutorUserId, null);
        return bookings.Select((b, i) => new TutorPendingBookingDto
        {
            Booking = dtos[i],
            MinutesRemaining = Math.Max(0, (int)(GetResponseDeadline(b).Subtract(now)).TotalMinutes),
        }).ToList();
    }

    private async Task<TutorBooking> LoadForTutorActionAsync(int tutorUserId, int bookingId)
    {
        var booking = await BookingsWithDetails()
            .FirstOrDefaultAsync(b => b.Id == bookingId)
            ?? throw new InvalidOperationException("Réservation introuvable.");
        if (booking.TutorProfile?.UserId != tutorUserId)
            throw new InvalidOperationException("Cette réservation ne t'appartient pas.");
        return booking;
    }

    /// <summary>
    /// Le répétiteur doit répondre dans son délai de préavis configuré, compté
    /// depuis la demande  sans jamais dépasser 1h avant le début de la
    /// séance (répondre après coup n'a pas de sens).
    /// </summary>
    public static DateTime GetResponseDeadline(TutorBooking b)
    {
        var byNotice = b.CreatedAt.AddHours(b.TutorProfile?.NoticeHours ?? 24);
        var sessionStart = b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.StartTime), DateTimeKind.Utc);
        var latest = sessionStart.AddHours(-1);
        return byNotice < latest ? byNotice : latest;
    }

    /// <summary>
    /// Prévient le payeur (et le tuteur s'il supporte des frais) d'un
    /// remboursement déjà crédité au portefeuille (lot 9.2). Plus d'alerte
    /// admin « remboursement manuel requis » : seul un échec technique du
    /// crédit alerte l'admin (TutorRefundService).
    /// </summary>
    private async Task NotifyRefundAsync(TutorBooking booking, TutorRefundDecision decision, LocalizedText reason)
    {
        var payerId = booking.PayerUserId ?? booking.StudentUserId;
        var date = $"{booking.SessionDate:dd/MM/yyyy}";
        var reasonLabel = reason.Fr;
        var reasonEn = reason.En;
        // Lot 10.6 : texte dans les deux langues, choisi selon le destinataire.
        LocalizedText message;
        if (decision.RefundXaf <= 0)
            message = decision.RefundPercent == 0
                ? new($"Ta séance du {date} a été {reasonLabel}. Politique d'annulation du tuteur : aucun remboursement pour une annulation aussi tardive.",
                      $"Your session on {date} was {reasonEn}. Tutor's cancellation policy: no refund for such a late cancellation.")
                : new($"Ta séance du {date} a été {reasonLabel}. Après déduction des frais Mobile Money ({decision.FeeRetainedXaf:0} XAF), il ne reste rien à rembourser.",
                      $"Your session on {date} was {reasonEn}. After deducting the Mobile Money fees ({decision.FeeRetainedXaf:0} XAF), there is nothing left to refund.");
        else if (decision.FeeBorneBy == TutorFeeBearer.Payer)
            message = new($"Ta séance du {date} a été {reasonLabel}. {decision.RefundXaf:0} XAF ont été crédités sur ton portefeuille WinPlus " +
                          $"({decision.RefundPercent} % selon la politique du tuteur, moins {decision.FeeRetainedXaf:0} XAF de frais Mobile Money).",
                          $"Your session on {date} was {reasonEn}. {decision.RefundXaf:0} XAF have been credited to your WinPlus wallet " +
                          $"({decision.RefundPercent}% under the tutor's policy, minus {decision.FeeRetainedXaf:0} XAF in Mobile Money fees).");
        else if (decision.Cause == TutorRefundCause.PayerCancelled && decision.RefundPercent < 100)
            message = new($"Ta séance du {date} a été {reasonLabel}. {decision.RefundXaf:0} XAF ont été crédités sur ton portefeuille WinPlus ({decision.RefundPercent} % selon la politique du tuteur).",
                          $"Your session on {date} was {reasonEn}. {decision.RefundXaf:0} XAF have been credited to your WinPlus wallet ({decision.RefundPercent}% under the tutor's policy).");
        else
            message = new($"Ta séance du {date} a été {reasonLabel}. {decision.RefundXaf:0} XAF ont été crédités sur ton portefeuille WinPlus (remboursement intégral).",
                          $"Your session on {date} was {reasonEn}. {decision.RefundXaf:0} XAF have been credited to your WinPlus wallet (full refund).");

        await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{payerId}", new("Réservation " + reasonLabel, "Booking " + reasonEn),
            message, userId: payerId, type: "TutorBooking");

        var tutorUserId = booking.TutorProfile?.UserId;
        if (tutorUserId.HasValue && booking.TutorFeeChargedXaf is > 0)
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{tutorUserId.Value}", new("Frais Mobile Money retenus", "Mobile Money fees withheld"),
                new($"La séance du {date} a été {reasonLabel} de ton fait : l'élève est remboursé intégralement et les frais Mobile Money " +
                    $"({booking.TutorFeeChargedXaf:0} XAF) ont été retenus sur ton solde, comme le prévoit la politique de tutorat.",
                    $"The session on {date} was {reasonEn} on your side: the student gets a full refund and the Mobile Money fees " +
                    $"({booking.TutorFeeChargedXaf:0} XAF) have been withheld from your balance, as set out in the tutoring policy."),
                userId: tutorUserId.Value, type: "TutorBooking");
    }

    /// <summary>Pas entre deux points de départ réservables, et unité de durée (17.2 : tranches de 30 min).</summary>
    private static readonly TimeSpan OccurrenceStep = TimeSpan.FromMinutes(TutorPricing.SliceMinutes);

    public async Task<List<TutorAvailabilityOccurrenceDto>> GetAvailabilityCalendarAsync(int tutorUserId, DateOnly weekStart)
    {
        weekStart = GetWeekStart(weekStart);
        var tutorProfile = await _context.TutorProfiles
            .Include(p => p.AvailabilitySlots)
            .FirstOrDefaultAsync(p => p.UserId == tutorUserId && p.IsActive)
            ?? throw new InvalidOperationException("Tuteur introuvable ou non actif.");

        var weekEnd = weekStart.AddDays(6);
        var weekBookings = await _context.TutorBookings
            .Where(b => b.TutorProfileId == tutorProfile.Id && b.SessionDate >= weekStart && b.SessionDate <= weekEnd && ActiveStatuses.Contains(b.Status))
            .ToListAsync();

        var weekClosed = tutorProfile.MaxSessionsPerWeek is int max && weekBookings.Count >= max;
        var result = new List<TutorAvailabilityOccurrenceDto>();

        for (var i = 0; i < 7; i++)
        {
            var date = weekStart.AddDays(i);
            var dayOfWeek = (int)date.DayOfWeek;
            var dayBookings = weekBookings.Where(b => b.SessionDate == date).ToList();

            // Lot 9.1 : plages fusionnées (deux lignes contiguës = une plage
            // continue), un point de départ par tranche de 30 min, et depuis
            // chacun toute durée multiple de 30 min jusqu'à la prochaine
            // séance déjà réservée ou la fin de la plage (bornée par
            // _maxSessionMinutes). Une plage accueille ainsi plusieurs
            // réservations de personnes différentes à la suite.
            foreach (var range in TutorPricing.MergedRanges(tutorProfile.AvailabilitySlots, dayOfWeek))
            {
                for (var start = TutorPricing.CeilToSlice(range.Start); start + OccurrenceStep <= range.End; start += OccurrenceStep)
                {
                    var s0 = start;
                    if (dayBookings.Any(b => b.StartTime <= s0 && b.EndTime > s0)) continue;

                    var freeUntil = range.End;
                    var nextBooking = dayBookings.Where(b => b.StartTime > s0).Select(b => b.StartTime).DefaultIfEmpty(range.End).Min();
                    if (nextBooking < freeUntil) freeUntil = nextBooking;
                    var maxMinutes = (int)(freeUntil - start).TotalMinutes / TutorPricing.SliceMinutes * TutorPricing.SliceMinutes;
                    maxMinutes = Math.Min(maxMinutes, _maxSessionMinutes);
                    if (maxMinutes < TutorPricing.SliceMinutes) continue;

                    var availableDurations = Enumerable.Range(1, maxMinutes / TutorPricing.SliceMinutes)
                        .Select(n => n * TutorPricing.SliceMinutes)
                        .ToList();

                    var sessionStartUtc = date.ToDateTime(TimeOnly.FromTimeSpan(start), DateTimeKind.Utc);
                    var respectsNotice = sessionStartUtc >= DateTime.UtcNow.AddHours(tutorProfile.NoticeHours);

                    result.Add(new TutorAvailabilityOccurrenceDto
                    {
                        Date = date,
                        StartTime = start.ToString(@"hh\:mm"),
                        AvailableDurationsMinutes = availableDurations,
                        MaxDurationMinutes = maxMinutes,
                        IsBookable = !weekClosed && respectsNotice && !tutorProfile.IsOnVacation,
                    });
                }
            }
        }

        return result.OrderBy(o => o.Date).ThenBy(o => o.StartTime).ToList();
    }

    public async Task<bool> TryHandleNotchPayWebhookAsync(string eventId, string eventType, NotchPayWebhookTransaction transaction)
    {
        if (string.IsNullOrEmpty(transaction.Reference) || !transaction.Reference.StartsWith($"{ReferencePrefix}-"))
            return false;

        var booking = await BookingsWithDetails()
            .FirstOrDefaultAsync(b => b.NotchpayReference == transaction.Reference);
        if (booking == null && ModulePayments.IdFromReference(transaction.Reference, ReferencePrefix) is int id)
            booking = await BookingsWithDetails().FirstOrDefaultAsync(b => b.Id == id && b.TutorEngagementId == null && b.PaymentMethod != TutorPaymentMethods.Wallet);
        if (booking == null)
        {
            await ModulePayments.UnknownReferenceAsync(_context, _ntfy, _logger, transaction);
            return true;
        }

        await SettlePaymentAsync(booking, await ModulePayments.FromWebhookAsync(_notchPay, booking.NotchpayReference, transaction, _logger), DateTime.UtcNow);
        // Rejeu NotchPay : le statut ne change plus ; les écritures sont
        // seulement resynchronisées (idempotent), comme avant.
        await SyncWalletAsync(booking.Id);
        return true;
    }

    private enum PaymentOutcome { None, Confirmed, Failed, RefundedLate }

    /// <summary>
    /// Traitement unique de l'issue d'un paiement Mobile Money (notification ou vérification périodique) : montant
    /// comparé au prix figé, état relu sous verrou, appliqué une seule fois. Une séance déjà annulée ou un paiement
    /// déjà échoué, finalement encaissé, est rendu au payeur. Renvoie vrai si la réservation a changé.
    /// </summary>
    private async Task<bool> SettlePaymentAsync(TutorBooking booking, ProviderAnswer answer, DateTime nowUtc)
    {
        if (answer.State is ProviderState.Silent or ProviderState.Pending) return false;
        string? mismatch = null;
        TutorRefundDecision? refund = null;
        var outcome = await ModulePayments.LockedAsync(_context, _wallet, booking.Id, async () =>
        {
            await ModulePayments.HoldRowAsync(_context, "TutorBookings", booking.Id);
            await _context.Entry(booking).ReloadAsync();
            // « refunded » / « forfeited » (lot 9.2) sont finaux : un webhook rejoué après le remboursement d'un
            // encaissement tardif (17.15) ne remet pas le paiement à « completed ».
            if (booking.PaymentStatus is "refunded" or "forfeited") return PaymentOutcome.None;
            var interrupted = IsPaidButCancelled(booking);
            if (booking.PaymentStatus == "completed" && !interrupted) return PaymentOutcome.None;

            if (answer.State == ProviderState.Failed)
            {
                if (booking.PaymentStatus != "pending") return PaymentOutcome.None;
                booking.PaymentStatus = "failed";
                booking.Status = "cancelled";
                booking.CancellationReason ??= "Paiement échoué.";
                booking.UpdatedAt = DateTime.UtcNow;
                await _context.SaveChangesAsync();
                return PaymentOutcome.Failed;
            }

            // Défense en profondeur (même règle que PaymentService, Module 17) : un paiement confirmé pour un autre
            // montant que le prix figé de la séance ne la confirme pas ; l'administrateur est alerté.
            mismatch = interrupted ? null : ModulePayments.Mismatch(booking.PriceXaf, answer);
            if (mismatch != null) return PaymentOutcome.None;

            // Frais NotchPay figés au moment de l'encaissement (17.9) : un
            // changement ultérieur du taux configuré ne modifie pas le
            // remboursement d'une séance déjà payée.
            booking.PaymentStatus = "completed";
            booking.NotchpayReference ??= answer.Transaction.Reference;
            booking.PaymentMethod ??= TutorPaymentMethods.MobileMoney;
            booking.PaymentFeeXaf ??= TutorRefundRules.NotchPayFee(booking.PriceXaf, _policy.NotchPayFeePercent);
            booking.UpdatedAt = DateTime.UtcNow;

            // Confirmation si tardive que le tuteur n'a plus le temps de répondre : traitée comme un paiement
            // abandonné, sinon l'expiration retiendrait les frais sur un tuteur qui n'a jamais vu la demande.
            if (booking.Status == "pending_payment" && booking.CreatedAt <= nowUtc - ModulePayments.AbandonedAfter && nowUtc >= GetResponseDeadline(booking))
            {
                booking.Status = "cancelled";
                booking.CancellationReason = AbandonedPaymentReason;
                booking.CancelledAt = nowUtc;
            }

            if (booking.Status == "cancelled")
            {
                // Paiement confirmé après une annulation par l'élève, ou après
                // l'expiration du paiement à 2 h (17.15, créneau déjà libéré) :
                // la séance ne reprend jamais vie, le montant payé est rendu au
                // portefeuille du payeur, frais Mobile Money déduits comme pour
                // toute annulation du payeur (même règle que le mensuel).
                refund = await _refunds.RefundAsync(booking, TutorRefundCause.PayerCancelled, overridePercent: 100);
                return PaymentOutcome.RefundedLate;
            }

            // Le paiement réussi ne confirme pas la séance : le répétiteur doit
            // encore accepter (US-REP-05). Le revenu du tuteur reste « en
            // attente » au registre jusqu'à la fin de la fenêtre de contestation.
            booking.Status = "pending_tutor_approval";
            await _context.SaveChangesAsync();
            return PaymentOutcome.Confirmed;
        });

        if (mismatch != null)
            await ModulePayments.AlertOnceAsync(_context, _ntfy, _logger, $"ecart:TBK:{booking.Id}", "Écart de montant sur un paiement de séance",
                $"Réservation #{booking.Id}, réf. {booking.NotchpayReference} : {mismatch}. La séance n'a pas été confirmée, vérification manuelle requise.");
        switch (outcome)
        {
            case PaymentOutcome.Failed:
                var failedPayer = booking.PayerUserId ?? booking.StudentUserId;
                await SafePublishAsync(failedPayer, new("Paiement échoué - séance annulée", "Payment failed - session cancelled"),
                    new($"Le paiement Mobile Money de ta séance du {booking.SessionDate:dd/MM/yyyy} n'a pas abouti : la demande est annulée et le créneau libéré.",
                        $"The Mobile Money payment for your session on {booking.SessionDate:dd/MM/yyyy} did not go through: the request is cancelled and the slot freed."));
                break;
            case PaymentOutcome.RefundedLate:
                await SyncWalletAsync(booking.Id);
                await ModulePayments.AlertOnceAsync(_context, _ntfy, _logger, $"tardif:TBK:{booking.Id}", "Paiement reçu sur une séance annulée",
                    $"Réservation #{booking.Id}, séance du {booking.SessionDate:dd/MM/yyyy}, {booking.PriceXaf:0} XAF, réf. {booking.NotchpayReference} : encaissée après l'annulation. " +
                    $"{refund?.RefundXaf ?? 0:0} XAF rendus au portefeuille du compte #{booking.PayerUserId ?? booking.StudentUserId}, rien d'autre à faire.");
                if (refund != null)
                {
                    try { await NotifyRefundAsync(booking, refund, new("annulée avant la réception du paiement", "cancelled before the payment was received")); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Remboursement de la réservation {BookingId} non notifié", booking.Id); }
                }
                break;
            case PaymentOutcome.Confirmed:
                await AfterPaymentConfirmedAsync(booking);
                break;
        }
        return outcome != PaymentOutcome.None;
    }

    /// <summary>Encaissée puis annulée sans décision de remboursement : annulation croisée avec la confirmation du paiement, ou passage interrompu.</summary>
    private static bool IsPaidButCancelled(TutorBooking b) =>
        b.Status == "cancelled" && b.PaymentStatus == "completed" && b.RefundedAt == null && b.PaymentFeeXaf != null;

    private async Task AfterPaymentConfirmedAsync(TutorBooking booking)
    {
        await SyncWalletAsync(booking.Id);
        // Lot 9.5 (17.17) : paiement lancé avant la suspension du présentiel
        // du tuteur, encaissé après : la demande ne lui est pas proposée,
        // elle est refusée et remboursée intégralement tout de suite.
        if (TutorInPersonPolicy.IsInPerson(booking.Mode) && booking.TutorEngagementId == null)
        {
            if (booking.TutorProfile == null)
                await _context.Entry(booking).Reference(b => b.TutorProfile).LoadAsync();
            if (TutorInPersonRequestCloser.MustClose(booking.TutorProfile, booking.Mode))
            {
                await new TutorInPersonRequestCloser(_context, _refunds, _ntfy, _logger).CloseBookingAsync(booking.Id);
                await SyncWalletAsync(booking.Id);
                return;
            }
        }
        // Lot 10.3 : conversion serveur, sans effet si elle est déjà enregistrée ; ne lève jamais.
        if (_conversions != null && booking.NotchpayReference is { Length: > 0 } reference)
            await _conversions.RecordTutorBookingPurchaseAsync(reference);
        try { await NotifyPaymentConfirmedAsync(booking); }
        catch (Exception ex) { _logger.LogWarning(ex, "Réservation {BookingId} payée, notification non envoyée", booking.Id); }
    }

    // ── Tâches de fond (TutorBookingLifecycleService, suivi 17.15) ─────────

    /// <summary>Motif posé sur une séance unique dont le paiement Mobile Money n'a pas été confirmé à temps.</summary>
    public const string AbandonedPaymentReason = "Paiement Mobile Money non confirmé : créneau libéré.";

    /// <summary>Délai après l'heure de fin au-delà duquel une séance confirmée non marquée passe en « effectuée » (17.15).</summary>
    public static readonly TimeSpan AutoCompleteDelay = TimeSpan.FromHours(24);

    /// <summary>
    /// Même mécanisme que <see cref="TutorEngagementService.CancelAbandonedPaymentsAsync"/>
    /// (même délai de 2 h) : la séance passe en « cancelled », ce qui libère le
    /// créneau (seuls pending_payment, pending_tutor_approval et confirmed
    /// l'occupent). Le webhook d'un encaissement tardif trouve alors une séance
    /// annulée et rembourse le payeur sans la confirmer. Les séances d'un
    /// engagement mensuel sont exclues : l'engagement entier est annulé.
    ///
    /// NotchPay est toujours interrogé d'abord (31/12) : un paiement encaissé dont la notification s'est perdue
    /// confirme la demande, un silence de NotchPay ne l'annule pas avant 24 h de plus, et une séance annulée ou
    /// échouée est revérifiée 48 h. Renvoie le nombre de réservations modifiées.
    /// </summary>
    public async Task<int> CancelAbandonedPaymentsAsync(DateTime nowUtc)
    {
        var recent = nowUtc.AddMinutes(-10);
        var lateSince = nowUtc - ModulePayments.LateCheckWindow;
        var ids = await _context.TutorBookings.AsNoTracking()
            .Where(b => b.TutorEngagementId == null
                && ((b.Status == "pending_payment" && b.PaymentStatus == "pending" && b.CreatedAt <= recent)
                    || (b.Status == "cancelled" && (b.PaymentStatus == "pending" || b.PaymentStatus == "failed") && b.NotchpayReference != null && b.CreatedAt >= lateSince)
                    || (b.Status == "cancelled" && b.PaymentStatus == "completed" && b.RefundedAt == null && b.PaymentFeeXaf != null
                        && b.NotchpayReference != null && b.UpdatedAt >= lateSince)))
            .OrderByDescending(b => b.Status == "pending_payment").ThenBy(b => b.Id).Take(ModulePayments.BatchSize)
            .Select(b => b.Id).ToListAsync();
        var done = 0;
        foreach (var id in ids)
        {
            try { if (await VerifyPaymentAsync(id, nowUtc)) done++; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Vérification du paiement de la réservation {BookingId} en échec", id);
                _context.ChangeTracker.Clear();
            }
        }
        return done;
    }

    private async Task<bool> VerifyPaymentAsync(int id, DateTime nowUtc)
    {
        var b = await BookingsWithDetails().FirstOrDefaultAsync(x => x.Id == id);
        if (b == null) return false;
        var answer = IsPaidButCancelled(b)
            ? new ProviderAnswer(ProviderState.Completed, new NotchPayWebhookTransaction { Reference = b.NotchpayReference })
            : b.NotchpayReference is { Length: > 0 } reference
                ? await ModulePayments.AskAsync(_notchPay, reference, _logger)
                : new ProviderAnswer(ProviderState.Pending, new NotchPayWebhookTransaction());
        if (await SettlePaymentAsync(b, answer, nowUtc)) return true;
        if (b.Status != "pending_payment" || !ModulePayments.IsAbandoned(b.CreatedAt, nowUtc, answer.State)) return false;

        var cancelled = await ModulePayments.LockedAsync(_context, _wallet, b.Id, async () =>
        {
            await ModulePayments.HoldRowAsync(_context, "TutorBookings", b.Id);
            await _context.Entry(b).ReloadAsync();
            if (b.Status != "pending_payment" || b.PaymentStatus != "pending") return false;
            b.Status = "cancelled";
            b.CancellationReason = AbandonedPaymentReason;
            b.CancelledAt = nowUtc;
            b.UpdatedAt = nowUtc;
            await _context.SaveChangesAsync();
            return true;
        });
        if (!cancelled) return false;

        if (answer.State == ProviderState.Silent)
            await ModulePayments.AlertOnceAsync(_context, _ntfy, _logger, $"silence:TBK:{b.Id}", "Paiement de séance non vérifié chez NotchPay",
                $"Réservation #{b.Id}, {b.PriceXaf:0} XAF, réf. {b.NotchpayReference} : NotchPay ne répond pas depuis plus de 24 heures, la séance est annulée. Vérifier à la main si le paiement a été encaissé.");
        await SafePublishAsync(b.BookedByUserId ?? b.PayerUserId ?? b.StudentUserId,
            new("Paiement non confirmé - séance annulée", "Payment not confirmed - session cancelled"),
            new($"Le paiement Mobile Money de ta séance du {b.SessionDate:dd/MM/yyyy} n'a pas été confirmé à temps : la demande est annulée et le créneau libéré. " +
                "Si ton compte Mobile Money a quand même été débité, le montant sera crédité sur ton portefeuille WinPlus.",
                $"The Mobile Money payment for your session on {b.SessionDate:dd/MM/yyyy} was not confirmed in time: the request is cancelled and the slot freed. " +
                "If your Mobile Money account was debited anyway, the amount will be credited to your WinPlus wallet."));
        return true;
    }

    /// <summary>
    /// 17.15 : une séance confirmée que le tuteur n'a pas marquée effectuée
    /// passe en « completed » 24 h après son heure de fin. Seul le statut
    /// « confirmed » est concerné : une séance annulée, refusée, contestée ou
    /// déjà effectuée n'est jamais touchée (rejouer la tâche ne change rien).
    /// <see cref="TutorBooking.CompletedAt"/> prend l'instant du passage : la
    /// fenêtre de contestation court à partir de là, puis la libération
    /// habituelle (TutorBookingLifecycleService) s'applique.
    /// </summary>
    public async Task<int> AutoCompleteOverdueAsync(DateTime nowUtc)
    {
        var latestDate = DateOnly.FromDateTime(nowUtc - AutoCompleteDelay);
        var candidates = await BookingsWithDetails()
            .Where(b => b.Status == "confirmed" && b.CompletedAt == null && b.RefundedAt == null && b.SessionDate <= latestDate)
            .ToListAsync();
        var due = candidates
            .Where(b => b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.EndTime), DateTimeKind.Utc) + AutoCompleteDelay <= nowUtc)
            .ToList();

        var done = 0;
        foreach (var booking in due)
        {
            try
            {
                booking.Status = "completed";
                booking.CompletedAt = nowUtc;
                booking.UpdatedAt = nowUtc;
                await _context.SaveChangesAsync();
                done++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Passage automatique en « effectuée » de la réservation {BookingId} non enregistré", booking.Id);
                _context.Entry(booking).State = EntityState.Detached;
                continue;
            }

            var date = $"{booking.SessionDate:dd/MM/yyyy}";
            if (booking.TutorProfile?.UserId is int tutorUserId)
                await SafePublishAsync(tutorUserId, new("Séance marquée effectuée automatiquement", "Session automatically marked as done"),
                    new($"Ta séance du {date} n'avait pas été marquée effectuée 24 h après sa fin : elle l'a été automatiquement. " +
                        $"Sans contestation dans les {_policy.DisputeWindowHours} h, ta part sera versée sur ton solde WinPlus.",
                        $"Your session on {date} had not been marked as done 24 h after it ended, so it was marked automatically. " +
                        $"If there is no dispute within {_policy.DisputeWindowHours} h, your share will be paid into your WinPlus balance."));
            var ids = new HashSet<int>(ParticipantIds(booking)) { booking.PayerUserId ?? booking.StudentUserId };
            foreach (var id in ids)
                await SafePublishAsync(id, new("Séance considérée comme effectuée", "Session considered done"),
                    new($"La séance du {date} est considérée comme effectuée. Si elle n'a pas eu lieu ou s'est mal passée, tu as {_policy.DisputeWindowHours} h pour la contester ; " +
                        "ensuite le paiement est versé au tuteur.",
                        $"The session on {date} is considered done. If it did not take place or went badly, you have {_policy.DisputeWindowHours} h to dispute it; " +
                        "after that, the payment is released to the tutor."));
        }
        return done;
    }

    private async Task SafePublishAsync(int userId, LocalizedText title, LocalizedText message)
    {
        try { await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{userId}", title, message, userId: userId, type: "TutorBooking"); }
        catch (Exception ex) { _logger.LogWarning(ex, "Notification de séance non envoyée au compte {User}", userId); }
    }

    /// <summary>Paiement encaissé (NotchPay ou solde) : la demande part au tuteur.</summary>
    private async Task NotifyPaymentConfirmedAsync(TutorBooking booking)
    {
        if (booking.TutorProfile == null)
            await _context.Entry(booking).Reference(b => b.TutorProfile).LoadAsync();
        var tutorUserId = booking.TutorProfile?.UserId;
        var topicsText = booking.Topics.Count > 0 ? $" Sujets : {string.Join(", ", booking.Topics.Select(t => t.Label))}." : "";
        var topicsTextEn = booking.Topics.Count > 0 ? $" Topics: {string.Join(", ", booking.Topics.Select(t => t.Label))}." : "";
        if (tutorUserId.HasValue)
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{tutorUserId.Value}",
                booking.IsTrial ? new("Nouvelle demande de séance d'essai", "New trial session request") : new("Nouvelle demande de réservation", "New booking request"),
                new($"Séance du {booking.SessionDate:dd/MM/yyyy} de {booking.StartTime:hh\\:mm} à {booking.EndTime:hh\\:mm}{(booking.Subject != null ? $" ({booking.Subject})" : "")}.{topicsText} Réponds avant expiration du délai.",
                    $"Session on {booking.SessionDate:dd/MM/yyyy} from {booking.StartTime:hh\\:mm} to {booking.EndTime:hh\\:mm}{(booking.Subject != null ? $" ({booking.Subject})" : "")}.{topicsTextEn} Reply before the deadline."),
                priority: "high", userId: tutorUserId.Value, type: "TutorBooking");
        var payerId = booking.PayerUserId ?? booking.StudentUserId;
        if (booking.PriceXaf <= 0)
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{payerId}", new("Demande envoyée : en attente du tuteur", "Request sent, waiting for the tutor"),
                new($"Ta séance d'essai gratuite du {booking.SessionDate:dd/MM/yyyy} est en attente d'acceptation par le tuteur.",
                    $"Your free trial session on {booking.SessionDate:dd/MM/yyyy} is waiting for the tutor to accept it."),
                userId: payerId, type: "TutorBooking");
        else
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{payerId}", new("Paiement reçu : en attente du tuteur", "Payment received, waiting for the tutor"),
                new($"Ta demande du {booking.SessionDate:dd/MM/yyyy} est payée et en attente d'acceptation par le tuteur.",
                    $"Your request for {booking.SessionDate:dd/MM/yyyy} is paid and waiting for the tutor to accept it."),
                userId: payerId, type: "TutorBooking");

        // Lot 9.3 : chaque élève pour qui la séance a été réservée (par un
        // parent, une institution, un membre du groupe) en est prévenu.
        foreach (var participantId in ParticipantIds(booking).Where(id => id != payerId && id != booking.BookedByUserId).Distinct())
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{participantId}", new("Une séance a été réservée pour toi", "A session has been booked for you"),
                new($"Séance du {booking.SessionDate:dd/MM/yyyy} de {booking.StartTime:hh\\:mm} à {booking.EndTime:hh\\:mm}, en attente d'acceptation du tuteur. Retrouve-la dans Mes séances.",
                    $"Session on {booking.SessionDate:dd/MM/yyyy} from {booking.StartTime:hh\\:mm} to {booking.EndTime:hh\\:mm}, waiting for the tutor to accept. Find it in My sessions."),
                userId: participantId, type: "TutorBooking");
    }

    /// <summary>
    /// Lot 2, Module 1 : traduit l'état de la réservation en écritures du
    /// journal (revenu en attente au paiement, confirmé à la libération de
    /// l'escrow, annulé au remboursement). Idempotent ; un échec est rattrapé
    /// par WalletReconciliationService et n'interrompt jamais le flux.
    /// </summary>
    private async Task SyncWalletAsync(int bookingId)
    {
        try { await _wallet.SyncTutorBookingAsync(bookingId); }
        catch (Exception ex) { _logger.LogError(ex, "Écritures de la réservation {BookingId} non posées (réconciliation à venir)", bookingId); }
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private async Task<int> CountActiveBookingsInWeekAsync(int tutorProfileId, DateOnly weekStart)
    {
        var weekEnd = weekStart.AddDays(6);
        return await _context.TutorBookings.CountAsync(b =>
            b.TutorProfileId == tutorProfileId && b.SessionDate >= weekStart && b.SessionDate <= weekEnd && ActiveStatuses.Contains(b.Status));
    }

    public static DateOnly GetWeekStart(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    private static string? DisplayName(User? u) =>
        u == null ? null : ($"{u.FirstName} {u.LastName}".Trim() is { Length: > 0 } n ? n : u.Email?.Split('@')[0]);

    /// <summary>
    /// Conversion d'une liste (lot 9.3) : charge en une requête les noms des
    /// institutions payeuses et renseigne les indicateurs du compte connecté.
    /// </summary>
    private async Task<List<TutorBookingDto>> MapManyAsync(List<TutorBooking> bookings, int? viewerUserId, int? viewerInstitutionId)
    {
        var institutionIds = bookings.Where(b => b.PayerInstitutionId != null).Select(b => b.PayerInstitutionId!.Value).Distinct().ToList();
        var names = institutionIds.Count == 0
            ? new Dictionary<int, string>()
            : await _context.Institutions.AsNoTracking().IgnoreQueryFilters()
                .Where(i => institutionIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Name);

        // Lot 9.5 : avis et signalements déjà faits par le compte connecté (deux requêtes pour la liste).
        var myRatings = new Dictionary<int, int>();
        var myReports = new HashSet<int>();
        if (viewerUserId is int viewer && bookings.Count > 0)
        {
            var ids = bookings.Select(b => b.Id).ToList();
            // 17.17 : pour un compte institution, l'avis déjà donné par un autre
            // compte de la même institution compte comme le sien (un avis par institution).
            myRatings = (await _context.TutorReviews.AsNoTracking()
                .Where(r => ids.Contains(r.TutorBookingId)
                            && (r.StudentUserId == viewer || (viewerInstitutionId != null && r.ReviewerInstitutionId == viewerInstitutionId)))
                .Select(r => new { r.TutorBookingId, r.Rating, Mine = r.StudentUserId == viewer })
                .ToListAsync())
                .GroupBy(r => r.TutorBookingId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.Mine).First().Rating);
            myReports = (await _context.TutorReports.AsNoTracking()
                .Where(r => ids.Contains(r.TutorBookingId) && r.ReporterUserId == viewer)
                .Select(r => r.TutorBookingId).ToListAsync()).ToHashSet();
        }

        // Lot 9.6 : état du support de séance WinAI (le tuteur voit aussi ses
        // brouillons ; les autres seulement un support partagé).
        var materials = new Dictionary<int, (int TutorUserId, int Version, int? SharedVersion)>();
        if (bookings.Count > 0)
        {
            var ids = bookings.Select(b => b.Id).ToList();
            materials = (await _context.TutorSessionMaterials.AsNoTracking()
                .Where(m => ids.Contains(m.TutorBookingId))
                .Select(m => new { m.TutorBookingId, m.TutorUserId, m.Version, m.SharedVersion })
                .ToListAsync())
                .ToDictionary(m => m.TutorBookingId, m => (m.TutorUserId, m.Version, m.SharedVersion));
        }

        return bookings.Select(b =>
        {
            var dto = MapToDto(b);
            if (b.PayerInstitutionId is int iid && names.TryGetValue(iid, out var n)) dto.PayerName = n;
            if (materials.TryGetValue(b.Id, out var mat))
            {
                var viewerIsTutor = viewerUserId != null && b.TutorProfile?.UserId == viewerUserId;
                dto.SessionMaterialStatus = viewerIsTutor
                    ? (mat.SharedVersion == null ? "draft" : mat.SharedVersion == mat.Version ? "shared" : "shared_with_changes")
                    : mat.SharedVersion != null && TutorSessionMaterialService.SharedStatuses.Contains(b.Status) ? "shared" : null;
            }
            if (viewerUserId is int v)
            {
                dto.ViewerIsPayer = IsPayerSide(b, v, viewerInstitutionId);
                dto.ViewerIsParticipant = IsParticipant(b, v);
                // Contester : participant ou payeur ; annuler : payeur seulement (CancelBookingAsync).
                if (!dto.ViewerIsPayer && !dto.ViewerIsParticipant) dto.CanDispute = false;

                var feedbackRole = TutorFeedbackRules.RoleOf(b, v, viewerInstitutionId);
                dto.MyReviewRating = myRatings.TryGetValue(b.Id, out var rating) ? rating : null;
                dto.HasReported = myReports.Contains(b.Id);
                dto.CanReview = feedbackRole != null && dto.MyReviewRating == null && TutorFeedbackRules.ReviewableStatuses.Contains(b.Status);
                dto.CanReport = feedbackRole != null && !dto.HasReported && TutorFeedbackRules.ReportableStatuses.Contains(b.Status);
            }
            return dto;
        }).ToList();
    }

    private TutorBookingDto MapToDto(TutorBooking b)
    {
        var now = DateTime.UtcNow;
        var participants = b.Participants.Count > 0
            ? b.Participants.OrderBy(p => p.StudentUserId == b.StudentUserId ? 0 : 1).ThenBy(p => p.Id)
                .Select(p => new TutorBookingParticipantDto { UserId = p.StudentUserId, Name = DisplayName(p.Student), AvatarUrl = p.Student?.AvatarUrl }).ToList()
            : new List<TutorBookingParticipantDto> { new() { UserId = b.StudentUserId, Name = DisplayName(b.Student), AvatarUrl = b.Student?.AvatarUrl } };
        var sessionEndUtc = b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.EndTime), DateTimeKind.Utc);
        var disputeDeadline = b.CompletedAt?.Add(_policy.DisputeWindow);
        return new TutorBookingDto
        {
            Id = b.Id,
            PublicId = b.PublicId,
            TutorUserId = b.TutorProfile?.UserId ?? 0,
            TutorName = b.TutorProfile?.User != null ? $"{b.TutorProfile.User.FirstName} {b.TutorProfile.User.LastName}".Trim() : null,
            TutorAvatarUrl = b.TutorProfile?.User?.AvatarUrl,
            StudentUserId = b.StudentUserId,
            StudentName = b.Student != null ? $"{b.Student.FirstName} {b.Student.LastName}".Trim() : null,
            SessionDate = b.SessionDate,
            StartTime = b.StartTime.ToString(@"hh\:mm"),
            EndTime = b.EndTime.ToString(@"hh\:mm"),
            Mode = b.Mode,
            LocationAddress = b.LocationAddress,
            LocationNote = b.LocationNote,
            IsTrial = b.IsTrial,
            PriceXaf = b.PriceXaf,
            Status = b.Status,
            PaymentStatus = b.PaymentStatus,
            NotchpayReference = b.NotchpayReference,
            CancellationReason = b.CancellationReason,
            CompletedAt = b.CompletedAt,
            EscrowReleasedAt = b.EscrowReleasedAt,
            DisputedAt = b.DisputedAt,
            DisputeReason = b.DisputeReason,
            DisputeResolution = b.DisputeResolution,
            DisputeResolutionNote = b.DisputeResolutionNote,
            DisputeResolvedAt = b.DisputeResolvedAt,
            Subject = b.Subject,
            Topics = b.Topics.Select(t => t.Label).ToList(),
            DurationMinutes = (int)(b.EndTime - b.StartTime).TotalMinutes,
            PriceBreakdown = ParseBreakdown(b.PriceBreakdownJson),
            SummaryText = b.SummaryText,
            CanMarkCompleted = b.Status == "confirmed" && now >= sessionEndUtc,
            CanDispute = b.Status == "completed" && disputeDeadline.HasValue && b.EscrowReleasedAt == null && now <= disputeDeadline.Value,
            DisputeDeadline = b.Status == "completed" && b.EscrowReleasedAt == null ? disputeDeadline : null,
            DisputeWindowHours = _policy.DisputeWindowHours,
            PaymentMethod = b.PaymentMethod ?? (b.NotchpayReference != null ? TutorPaymentMethods.MobileMoney : null),
            RefundedAt = b.RefundedAt,
            RefundCause = b.RefundCause,
            RefundPercent = b.RefundPercent,
            RefundAmountXaf = b.RefundAmountXaf,
            RefundFeeXaf = b.RefundFeeXaf,
            RefundFeeBorneBy = b.RefundFeeBorneBy,
            TutorFeeChargedXaf = b.TutorFeeChargedXaf,
            TutorRetainedXaf = b.TutorRetainedXaf,
            PayerType = b.PayerType ?? TutorPayerTypes.Student,
            PayerUserId = b.PayerUserId ?? b.StudentUserId,
            PayerName = b.PayerUserId == null || b.PayerUserId == b.StudentUserId ? DisplayName(b.Student) ?? DisplayName(b.Payer) : DisplayName(b.Payer),
            BookedByUserId = b.BookedByUserId,
            PayerInstitutionId = b.PayerInstitutionId,
            StudyGroupId = b.StudyGroupId,
            StudyGroupName = b.StudyGroup?.Name,
            ParticipantCount = Math.Max(b.ParticipantCount, participants.Count),
            Participants = participants,
            TutorAssignmentId = b.TutorAssignmentId,
            ObjectType = b.ObjectType,
            TutorEngagementId = b.TutorEngagementId,
            CreatedAt = b.CreatedAt,
        };
    }

    private static TutorPriceQuoteDto? ParseBreakdown(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<TutorPriceQuoteDto>(json, QuoteJson); }
        catch (JsonException) { return null; }
    }

    private async Task<TutorBookingDto> MapToDtoAsync(TutorBooking b)
    {
        if (b.TutorProfile?.User == null)
            await _context.Entry(b).Reference(x => x.TutorProfile!).Query().Include(p => p.User).LoadAsync();
        // Lot 9.3 : noms des participants, du payeur et du groupe (réservation tout juste créée).
        await _context.Entry(b).Collection(x => x.Participants).Query().Include(p => p.Student).LoadAsync();
        if (b.PayerUserId != null && b.Payer == null) await _context.Entry(b).Reference(x => x.Payer).LoadAsync();
        if (b.StudyGroupId != null && b.StudyGroup == null) await _context.Entry(b).Reference(x => x.StudyGroup).LoadAsync();
        var viewer = b.BookedByUserId ?? b.PayerUserId ?? b.StudentUserId;
        return (await MapManyAsync(new List<TutorBooking> { b }, viewer, b.PayerInstitutionId))[0];
    }

    public async Task<TutorBookingDto> SetSummaryAsync(int tutorUserId, int bookingId, string summaryText)
    {
        var booking = await LoadForTutorActionAsync(tutorUserId, bookingId);
        if (booking.Status is not ("completed" or "disputed"))
            throw new InvalidOperationException("Le compte-rendu n'est disponible qu'après la séance.");
        booking.SummaryText = summaryText;
        booking.UpdatedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();
        return MapToDto(booking);
    }

    private static readonly string[] ValidDisputeResolutions = { "refunded_full", "refunded_partial", "released_to_tutor" };

    public async Task<TutorBookingDto> ResolveDisputeAsync(int adminUserId, int bookingId, string resolution, string? note, decimal? amountXaf = null)
    {
        if (!ValidDisputeResolutions.Contains(resolution))
            throw new InvalidOperationException("Décision invalide.");

        var booking = await BookingsWithDetails()
            .FirstOrDefaultAsync(b => b.Id == bookingId)
            ?? throw new InvalidOperationException("Réservation introuvable.");
        if (booking.Status != "disputed")
            throw new InvalidOperationException("Cette réservation n'est pas en litige.");

        // Module 29 : le remboursement partiel exige un montant explicite,
        // borné par le montant réellement bloqué en escrow — jamais davantage.
        decimal? refundAmount = null;
        if (resolution == "refunded_partial")
        {
            if (amountXaf is not > 0)
                throw new InvalidOperationException("Indique le montant remboursé pour un remboursement partiel.");
            refundAmount = RevenueSplit.Xaf(amountXaf.Value);
            if (refundAmount > booking.PriceXaf)
                throw new InvalidOperationException(
                    $"Le montant remboursé ({refundAmount:0} XAF) dépasse le montant bloqué ({booking.PriceXaf:0} XAF).");
        }

        booking.DisputeResolution = resolution;
        booking.DisputeResolutionNote = note;
        booking.DisputeResolvedByUserId = adminUserId;
        booking.DisputeResolvedAt = DateTime.UtcNow;
        booking.Status = resolution == "released_to_tutor" ? "completed" : "cancelled";
        booking.UpdatedAt = DateTime.UtcNow;

        if (resolution == "released_to_tutor")
        {
            booking.EscrowReleasedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
        else
        {
            // Lot 9.2 (17.9) : le payeur qui gagne le litige est crédité tout
            // de suite sur son portefeuille ; les frais NotchPay sont absorbés
            // par la plateforme. En remboursement partiel, la part conservée
            // par le tuteur (prix moins remboursement) est posée au registre
            // par SyncTutorBookingAsync, à la commission habituelle, avec les
            // clés d'avant le 9.2 (aucun doublon possible).
            await _refunds.RefundAsync(booking,
                resolution == "refunded_full" ? TutorRefundCause.DisputeRefundFull : TutorRefundCause.DisputeRefundPartial,
                refundAmount);
        }
        // Contre-passe l'écriture d'origine (en attente) ou la confirme selon
        // l'issue, et pose les écritures du remboursement : idempotent.
        await SyncWalletAsync(booking.Id);

        var decisionLabel = resolution switch
        {
            "refunded_full" => $"un remboursement total ({booking.RefundAmountXaf ?? booking.PriceXaf:0} XAF crédités sur le portefeuille WinPlus du payeur)",
            "refunded_partial" => $"un remboursement partiel ({booking.RefundAmountXaf ?? refundAmount:0} XAF crédités sur le portefeuille WinPlus du payeur)",
            _ => "la libération des fonds au tuteur",
        };
        var decisionLabelEn = resolution switch
        {
            "refunded_full" => $"a full refund ({booking.RefundAmountXaf ?? booking.PriceXaf:0} XAF credited to the payer's WinPlus wallet)",
            "refunded_partial" => $"a partial refund ({booking.RefundAmountXaf ?? refundAmount:0} XAF credited to the payer's WinPlus wallet)",
            _ => "release of the funds to the tutor",
        };
        var decisionMessage = new LocalizedText(
            $"Le support WinPlus a tranché : {decisionLabel} pour la séance du {booking.SessionDate:dd/MM/yyyy}.",
            $"WinPlus support has decided: {decisionLabelEn} for the session on {booking.SessionDate:dd/MM/yyyy}.");
        var payerId = booking.PayerUserId ?? booking.StudentUserId;
        await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{payerId}", new("Décision sur ton litige", "Decision on your dispute"),
            decisionMessage,
            userId: payerId, type: "TutorBooking");
        var tutorUserId = booking.TutorProfile?.UserId;
        if (tutorUserId.HasValue)
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{tutorUserId.Value}", new("Décision sur le litige", "Decision on the dispute"),
                decisionMessage,
                userId: tutorUserId.Value, type: "TutorBooking");

        return MapToDto(booking);
    }

    public async Task<List<TutorBookingDto>> GetDisputedBookingsAsync()
    {
        var bookings = await BookingsWithDetails()
            .Where(b => b.Status == "disputed")
            .OrderBy(b => b.DisputedAt)
            .ToListAsync();
        return await MapManyAsync(bookings, null, null);
    }
}
