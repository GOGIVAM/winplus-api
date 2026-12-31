using Backend.Data;
using Backend.Models.DTOs;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;
using Backend.Utils;

namespace Backend.Services;

/// <summary>
/// Sessions d'enseignement en ligne (Module 5  live/enregistrement/correction).
/// Annulation et remboursement suivent le même schéma honnête que
/// TutorBookingService (Module 6) : pas d'intégration de virement automatique
/// réel dans ce projet, le remboursement est "simulé" (statut + notification)
/// et le geste bancaire reste manuel côté admin.
/// </summary>
public class TeachingSessionService : ITeachingSessionService
{
    /// <summary>Préfixe de référence NotchPay des inscriptions à une session payante (Module 18).</summary>
    private const string ReferencePrefix = "SESS";

    private readonly ApplicationDbContext _context;
    private readonly INotchPayService _notchPay;
    private readonly INtfyService _ntfy;
    private readonly IEmailService _email;
    private readonly IWalletService _wallet;
    private readonly ILogger<TeachingSessionService> _logger;

    public TeachingSessionService(ApplicationDbContext context, INotchPayService notchPay, INtfyService ntfy, IEmailService email, IWalletService wallet, ILogger<TeachingSessionService> logger)
    {
        _context = context;
        _notchPay = notchPay;
        _ntfy = ntfy;
        _email = email;
        _wallet = wallet;
        _logger = logger;
    }

    public async Task<TeachingSessionDto> CreateAsync(int teacherId, CreateSessionRequestDto request)
    {
        if (request.Title.Trim().Length < 3) throw new InvalidOperationException("Le titre doit contenir au moins 3 caractères.");
        if (request.Type is not ("live" or "recording" or "correction")) throw new InvalidOperationException("Type de session invalide.");
        var duration = Math.Clamp((request.DurationMinutes / 15) * 15, 30, 180);
        if (!request.IsFree && (request.PriceXaf is null || request.PriceXaf <= 0))
            throw new InvalidOperationException("Indique un prix pour une session payante.");
        if (request.MaxParticipants is < 1 or > 100) request.MaxParticipants = null;

        var session = new Session
        {
            Title = request.Title.Trim(),
            Description = request.Description,
            Type = request.Type,
            Subject = request.Subject,
            Level = request.Level,
            StartDate = request.StartDate,
            EndDate = request.StartDate.AddMinutes(duration),
            DurationMinutes = duration,
            MaxParticipants = request.MaxParticipants,
            IsFree = request.IsFree,
            PriceXaf = request.IsFree ? null : request.PriceXaf,
            ExternalLink = request.ExternalLink,
            CreatedBy = teacherId,
            Status = "scheduled",
        };
        _context.Sessions.Add(session);
        await _context.SaveChangesAsync();

        return await MapToDtoAsync(session);
    }

    public async Task<List<TeachingSessionDto>> GetTeacherSessionsAsync(int teacherId, DateTime? from = null, DateTime? to = null)
    {
        var query = _context.Sessions.AsNoTracking().Where(s => s.CreatedBy == teacherId && !s.IsDeleted);
        if (from.HasValue) query = query.Where(s => s.EndDate >= from.Value);
        if (to.HasValue) query = query.Where(s => s.StartDate <= to.Value);

        var sessions = await query.OrderBy(s => s.StartDate).ToListAsync();
        var result = new List<TeachingSessionDto>();
        foreach (var s in sessions) result.Add(await MapToDtoAsync(s));
        return result;
    }

    public async Task<TeachingSessionDto?> GetByIdAsync(int id, int? viewerUserId = null)
    {
        var session = await _context.Sessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && !s.IsDeleted);
        if (session == null) return null;
        var dto = await MapToDtoAsync(session);
        // Audit des accès du 28/11/2026 : la fiche partait entière à tout compte
        // (lien de la séance payante, transcription, compte rendu, revenu).
        if (viewerUserId != session.CreatedBy)
        {
            dto.RevenueXaf = 0;
            var entitled = viewerUserId is int v && await _context.SessionEnrollments.AsNoTracking()
                .AnyAsync(e => e.SessionId == id && e.StudentId == v && (e.PaymentStatus == "free" || e.PaymentStatus == "paid"));
            if (!entitled) HidePrivate(dto);
        }
        return dto;
    }

    private static void HidePrivate(TeachingSessionDto dto)
    {
        dto.ExternalLink = null;
        dto.TranscriptText = null;
        dto.SummaryText = null;
    }

    public async Task<TeachingSessionDto> CancelAsync(int teacherId, int sessionId, CancelSessionRequestDto request)
    {
        var session = await _context.Sessions.Include(s => s.Enrollments).ThenInclude(e => e.Student)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.CreatedBy == teacherId && !s.IsDeleted)
            ?? throw new KeyNotFoundException("Session introuvable ou non autorisée.");

        if (session.Status == "cancelled") throw new InvalidOperationException("Cette session est déjà annulée.");

        session.Status = "cancelled";
        session.CancelledAt = DateTime.UtcNow;
        session.CancelledByUserId = teacherId;
        session.CancellationReason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason;
        await _context.SaveChangesAsync();

        // Notification (push + email) à tous les inscrits, remboursement pour
        // les inscriptions payées  US-SES-03.
        foreach (var enrollment in session.Enrollments.Where(e => e.PaymentStatus != "failed"))
        {
            // Awaité : en fire-and-forget, le DbContext scope requête pouvait être
            // détruit avant la fin de l'appel, faisant échouer PublishAsync
            // silencieusement (perte de la notification d'annulation).
            // Lot 10.6 : dans la langue de l'élève (User.Locale).
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{enrollment.StudentId}",
                new("Session annulée", "Session cancelled"),
                new($"La session « {session.Title} » du {session.StartDate:dd/MM/yyyy HH:mm} a été annulée par le professeur.",
                    $"The session \"{session.Title}\" on {session.StartDate:dd/MM/yyyy HH:mm} has been cancelled by the teacher."),
                userId: enrollment.StudentId, type: "SessionCancelled");

            if (enrollment.Student?.Email is { Length: > 0 } email)
            {
                _ = _email.SendGenericEmailAsync(email, "Session annulée · WinPlus",
                    $"<p>Bonjour,</p><p>La session <strong>{session.Title}</strong> prévue le " +
                    $"{session.StartDate:dd/MM/yyyy à HH:mm} a été annulée par le professeur." +
                    (enrollment.PaymentStatus == "paid" ? " Le remboursement de ta place est en cours." : "") +
                    "</p>",
                    NotificationCategory.Transactional);
            }

            if (enrollment.PaymentStatus == "paid")
            {
                enrollment.PaymentStatus = "refunded";
                await _ntfy.PublishAdminAsync("Remboursement manuel requis : session annulée",
                    $"Session #{session.Id} annulée : rembourser l'élève #{enrollment.StudentId} " +
                    $"({enrollment.PriceChargedXaf} XAF, réf. {enrollment.NotchpayReference}) via NotchPay/MoMo.",
                    tags: new[] { "moneybag" });
            }
        }
        await _context.SaveChangesAsync();

        // Module 18/30 : le revenu déjà compté pour le professeur (inscriptions
        // payées) doit être contre-passé, la vente étant annulée rétroactivement.
        foreach (var enrollment in session.Enrollments)
            await SyncWalletAsync(enrollment.Id);

        _logger.LogInformation("Session {SessionId} annulée par {TeacherId}, {Count} inscrit(s) notifié(s)", sessionId, teacherId, session.Enrollments.Count);
        return await MapToDtoAsync(session);
    }

    public async Task<TeachingSessionDto> EnrollAsync(int studentId, int sessionId, EnrollSessionRequestDto request)
    {
        var session = await _context.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId && !s.IsDeleted)
            ?? throw new KeyNotFoundException("Session introuvable.");
        if (session.Status != "scheduled") throw new InvalidOperationException("Cette session n'accepte plus d'inscriptions.");

        var enrollment = await _context.SessionEnrollments.FirstOrDefaultAsync(e => e.SessionId == sessionId && e.StudentId == studentId);
        if (enrollment != null && enrollment.PaymentStatus is not ("failed" or "pending"))
            throw new InvalidOperationException("Tu es déjà inscrit à cette session.");
        // Un premier paiement est tranché chez NotchPay avant d'en lancer un second.
        if (enrollment != null && await SettlePreviousPaymentAsync(enrollment))
            return await EnrollmentDtoAsync(session, enrollment);

        if (session.MaxParticipants.HasValue)
        {
            var count = await _context.SessionEnrollments.CountAsync(e => e.SessionId == sessionId && e.StudentId != studentId && e.PaymentStatus != "failed");
            if (count >= session.MaxParticipants.Value) throw new InvalidOperationException("Cette session est complète.");
        }

        var isFree = session.IsFree || session.PriceXaf is not > 0;
        if (!isFree && string.IsNullOrWhiteSpace(request.Phone))
            throw new InvalidOperationException("Numéro Mobile Money requis pour une session payante.");

        // L'inscription est enregistrée avant l'appel à NotchPay : un paiement validé retrouve toujours sa place.
        var isNew = enrollment == null;
        if (enrollment == null)
        {
            enrollment = new SessionEnrollment { SessionId = sessionId, StudentId = studentId };
            Reserve(enrollment, session, isFree);
            _context.SessionEnrollments.Add(enrollment);
            try { await _context.SaveChangesAsync(); }
            catch (DbUpdateException) when (_context.Database.IsRelational())
            {
                // Double clic : l'index unique (séance, élève) garde la première inscription.
                _context.Entry(enrollment).State = EntityState.Detached;
                throw new InvalidOperationException("Tu es déjà inscrit à cette session.");
            }
        }
        else
        {
            var previous = (enrollment.PaymentStatus, enrollment.NotchpayReference);
            var row = enrollment;
            var reserved = await ModulePayments.LockedAsync(_context, _wallet, row.Id, async () =>
            {
                await _context.Entry(row).ReloadAsync();
                if ((row.PaymentStatus, row.NotchpayReference) != previous) return false;
                Reserve(row, session, isFree);
                await _context.SaveChangesAsync();
                return true;
            });
            if (!reserved) throw new InvalidOperationException("Une inscription à cette session est déjà en cours.");
        }

        if (!isFree)
        {
            var student = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == studentId);
            var email = student?.Email ?? $"user{studentId}@winplus.cm";
            var name = $"{student?.FirstName} {student?.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(name)) name = email.Split('@')[0];
            var e164Phone = PhoneNumbers.ToE164Digits(request.Phone!);
            var channel = PhoneNumbers.CameroonMobileMoneyChannel(e164Phone);

            try
            {
                // Référence bâtie sur l'inscription : deux élèves dans la même seconde ne partagent plus la même.
                var result = await _notchPay.InitiatePaymentAsync(
                    e164Phone, session.PriceXaf!.Value, enrollment.Id,
                    $"WinPlus  {session.Title}", email, name, channel, ReferencePrefix);
                enrollment.NotchpayReference = result.Transaction?.Reference;
                await _context.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Échec initiation paiement pour l'inscription {EnrollmentId}, session {SessionId}", enrollment.Id, sessionId);
                // Refus net de NotchPay : rien n'a pu être débité, l'inscription neuve disparaît. Sinon (panne,
                // réponse perdue) elle reste en échec, pour retrouver un encaissement annoncé plus tard.
                if (isNew && ex is InvalidOperationException) _context.SessionEnrollments.Remove(enrollment);
                else enrollment.PaymentStatus = "failed";
                await _context.SaveChangesAsync();
                throw new InvalidOperationException("Impossible d'initier le paiement pour cette session.");
            }
        }

        return await EnrollmentDtoAsync(session, enrollment);
    }

    private static void Reserve(SessionEnrollment enrollment, Session session, bool isFree)
    {
        enrollment.PaymentStatus = isFree ? "free" : "pending";
        enrollment.PriceChargedXaf = isFree ? null : session.PriceXaf;
        enrollment.NotchpayReference = null;
        enrollment.EnrolledAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Avant une réinscription : vrai si le paiement précédent a finalement été encaissé (la place est acquise,
    /// rien de plus à payer), faux si un nouveau paiement peut être lancé, exception s'il n'est pas tranché.
    /// </summary>
    private async Task<bool> SettlePreviousPaymentAsync(SessionEnrollment enrollment)
    {
        var now = DateTime.UtcNow;
        var answer = enrollment.NotchpayReference is { Length: > 0 } reference
            ? await ModulePayments.AskAsync(_notchPay, reference, _logger)
            : new ProviderAnswer(ProviderState.Pending, new NotchPayWebhookTransaction());
        switch (answer.State)
        {
            case ProviderState.Completed:
                await SettleAsync(enrollment, answer);
                if (enrollment.PaymentStatus == "paid") return true;
                throw new InvalidOperationException("Un paiement a déjà été reçu pour cette session : notre équipe le vérifie.");
            case ProviderState.Failed:
                return false;
            default:
                var noTrace = string.IsNullOrEmpty(enrollment.NotchpayReference) && enrollment.PaymentStatus == "failed";
                if (noTrace || ModulePayments.IsAbandoned(enrollment.EnrolledAt, now, answer.State)) return false;
                throw new InvalidOperationException("Ton paiement précédent est encore en cours de vérification. Réessaie dans quelques minutes.");
        }
    }

    private async Task<TeachingSessionDto> EnrollmentDtoAsync(Session session, SessionEnrollment enrollment)
    {
        // Audit des accès du 28/11/2026 : le lien de la séance partait avant le paiement.
        var dto = await MapToDtoAsync(session);
        dto.RevenueXaf = 0;
        if (enrollment.PaymentStatus != "free" && enrollment.PaymentStatus != "paid") HidePrivate(dto);
        return dto;
    }

    public Task<bool> IsCreatedByAsync(int teacherId, int sessionId) =>
        _context.Sessions.AnyAsync(s => s.Id == sessionId && s.CreatedBy == teacherId);

    public async Task SetSummaryAsync(int teacherId, int sessionId, string summaryText)
    {
        var session = await _context.Sessions.FirstOrDefaultAsync(s => s.Id == sessionId && s.CreatedBy == teacherId)
            ?? throw new KeyNotFoundException("Session introuvable ou non autorisée.");
        session.SummaryText = summaryText;
        await _context.SaveChangesAsync();
    }

    /// <summary>
    /// Module 18 : avant cette correction, aucune notification de paiement ne
    /// traitait les références "SESS-" — l'inscription restait indéfiniment
    /// en attente de paiement, quel que soit le résultat réel chez NotchPay.
    /// Même patron que TutorBookingService.TryHandleNotchPayWebhookAsync.
    /// </summary>
    public async Task<bool> TryHandleNotchPayWebhookAsync(string eventId, string eventType, NotchPayWebhookTransaction transaction)
    {
        if (string.IsNullOrEmpty(transaction.Reference) || !transaction.Reference.StartsWith($"{ReferencePrefix}-"))
            return false;

        var enrollment = await _context.SessionEnrollments.FirstOrDefaultAsync(e => e.NotchpayReference == transaction.Reference);
        if (enrollment == null && ModulePayments.IdFromReference(transaction.Reference, ReferencePrefix) is int id)
            enrollment = await _context.SessionEnrollments.FirstOrDefaultAsync(e => e.Id == id && e.PaymentStatus != "free");
        if (enrollment == null)
        {
            await ModulePayments.UnknownReferenceAsync(_context, _ntfy, _logger, transaction);
            return true;
        }
        await SettleAsync(enrollment, await ModulePayments.FromWebhookAsync(_notchPay, enrollment.NotchpayReference, transaction, _logger));
        return true;
    }

    private enum SeatOutcome { None, Paid, Failed, Unavailable }

    /// <summary>
    /// Traitement unique de l'issue d'un paiement, quelle que soit la voie (notification, rapprochement,
    /// réinscription) : montant comparé, état relu sous verrou, appliqué une seule fois. Renvoie vrai si
    /// l'inscription a changé.
    /// </summary>
    private async Task<bool> SettleAsync(SessionEnrollment enrollment, ProviderAnswer answer)
    {
        if (answer.State is ProviderState.Silent or ProviderState.Pending) return false;
        var reference = enrollment.NotchpayReference;
        string? mismatch = null;
        Session? session = null;
        var outcome = await ModulePayments.LockedAsync(_context, _wallet, enrollment.Id, async () =>
        {
            await _context.Entry(enrollment).ReloadAsync();
            // Réinscription lancée entre-temps : cette issue concerne l'ancien paiement.
            if (enrollment.NotchpayReference != reference) return SeatOutcome.None;
            var late = enrollment.PaymentStatus == "failed";
            if (!late && enrollment.PaymentStatus != "pending") return SeatOutcome.None;

            if (answer.State == ProviderState.Failed)
            {
                // La place est libérée ; la ligne reste, pour une confirmation tardive ou une réinscription.
                if (late) return SeatOutcome.None;
                enrollment.PaymentStatus = "failed";
                await _context.SaveChangesAsync();
                return SeatOutcome.Failed;
            }

            mismatch = ModulePayments.Mismatch(enrollment.PriceChargedXaf ?? 0, answer);
            if (mismatch != null) return SeatOutcome.None;

            session = await _context.Sessions.AsNoTracking().FirstAsync(s => s.Id == enrollment.SessionId);
            var available = session.Status != "cancelled" && !session.IsDeleted;
            if (available && late)
            {
                // La place avait été rendue : elle a pu être reprise, ou la séance se terminer.
                available = session.EndDate > DateTime.UtcNow && (session.MaxParticipants is not int max
                    || await _context.SessionEnrollments.CountAsync(e => e.SessionId == session.Id && e.Id != enrollment.Id && e.PaymentStatus != "failed" && e.PaymentStatus != "refunded") < max);
            }
            enrollment.NotchpayReference ??= answer.Transaction.Reference;
            enrollment.PaymentStatus = available ? "paid" : "refunded";
            await _context.SaveChangesAsync();
            return available ? SeatOutcome.Paid : SeatOutcome.Unavailable;
        });

        if (mismatch != null)
            await ModulePayments.AlertOnceAsync(_context, _ntfy, _logger, $"ecart:SESS:{enrollment.Id}:{reference}", "Écart de montant sur un paiement de session",
                $"Session #{enrollment.SessionId}, inscription #{enrollment.Id}, élève #{enrollment.StudentId}, réf. {reference} : {mismatch}. La place n'a pas été confirmée, vérification manuelle requise.");
        if (outcome == SeatOutcome.Paid) await NotifyPaidAsync(enrollment, session!);
        if (outcome == SeatOutcome.Unavailable) await RefundManuallyAsync(enrollment, session!);
        // Rejouée sans effet si l'écriture existe : un passage interrompu après la confirmation est ainsi complété.
        if (enrollment.PaymentStatus == "paid") await SyncWalletAsync(enrollment.Id);
        return outcome != SeatOutcome.None;
    }

    private async Task NotifyPaidAsync(SessionEnrollment enrollment, Session session)
    {
        try
        {
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{enrollment.StudentId}",
                new("Inscription confirmée", "Registration confirmed"),
                new($"Ton inscription à la session « {session.Title} » est confirmée.",
                    $"Your registration for the session \"{session.Title}\" is confirmed."),
                userId: enrollment.StudentId, type: "SessionEnrollment");
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{session.CreatedBy}",
                new("Nouvelle inscription payante", "New paid registration"),
                new($"Un élève s'est inscrit et a payé pour « {session.Title} ».",
                    $"A student has registered and paid for \"{session.Title}\"."),
                userId: session.CreatedBy, type: "SessionEnrollment");
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Inscription {EnrollmentId} confirmée, notification non envoyée", enrollment.Id); }
    }

    /// <summary>
    /// Argent encaissé alors que la place n'existe plus : même règle que l'annulation d'une séance déjà payée
    /// (inscription « refunded », remboursement manuel demandé à l'administrateur).
    /// </summary>
    private async Task RefundManuallyAsync(SessionEnrollment enrollment, Session session)
    {
        var cancelled = session.Status == "cancelled";
        await ModulePayments.AlertOnceAsync(_context, _ntfy, _logger, $"rembourser:SESS:{enrollment.Id}:{enrollment.NotchpayReference}",
            cancelled ? "Remboursement manuel requis : session annulée" : "Remboursement manuel requis : place plus disponible",
            $"Session #{session.Id}, paiement confirmé trop tard : rembourser l'élève #{enrollment.StudentId} " +
            $"({enrollment.PriceChargedXaf:0} XAF, réf. {enrollment.NotchpayReference}) via NotchPay/MoMo.");
        try
        {
            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{enrollment.StudentId}",
                new("Paiement reçu trop tard", "Payment received too late"),
                new($"Ton paiement pour « {session.Title} » est arrivé alors que la place n'était plus disponible. Notre équipe s'occupe de ton remboursement.",
                    $"Your payment for \"{session.Title}\" arrived after the seat was no longer available. Our team is handling your refund."),
                userId: enrollment.StudentId, type: "SessionEnrollment");
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Inscription {EnrollmentId} à rembourser, élève non prévenu", enrollment.Id); }
    }

    /// <summary>
    /// Rapprochement NotchPay (TeachingSessionPaymentReconciliationService) : confirme les places payées dont la
    /// notification s'est perdue, libère celles qui ne le seront pas, et reprend un encaissement tardif.
    /// </summary>
    public async Task<int> ReconcilePaymentsAsync(DateTime now)
    {
        var recent = now.AddMinutes(-5);
        var lateSince = now - ModulePayments.LateCheckWindow;
        var ids = await _context.SessionEnrollments.AsNoTracking()
            .Where(e => (e.PaymentStatus == "pending" && e.EnrolledAt <= recent)
                || (e.PaymentStatus == "failed" && e.NotchpayReference != null && e.EnrolledAt >= lateSince)
                // Séance annulée pendant la confirmation du paiement.
                || (e.PaymentStatus == "paid" && e.Session!.Status == "cancelled" && e.Session.CancelledAt >= lateSince))
            .OrderByDescending(e => e.PaymentStatus == "pending").ThenBy(e => e.Id).Take(ModulePayments.BatchSize)
            .Select(e => e.Id).ToListAsync();
        var done = 0;
        foreach (var id in ids)
        {
            try { if (await ReconcileOneAsync(id, now)) done++; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Rapprochement de l'inscription {EnrollmentId} en échec", id);
                _context.ChangeTracker.Clear();
            }
        }
        return done;
    }

    private async Task<bool> ReconcileOneAsync(int id, DateTime now)
    {
        var enrollment = await _context.SessionEnrollments.FirstOrDefaultAsync(e => e.Id == id);
        if (enrollment == null) return false;
        if (enrollment.PaymentStatus == "paid") return await CloseCancelledSeatAsync(enrollment);

        var answer = enrollment.NotchpayReference is { Length: > 0 } reference
            ? await ModulePayments.AskAsync(_notchPay, reference, _logger)
            : new ProviderAnswer(ProviderState.Pending, new NotchPayWebhookTransaction());
        if (await SettleAsync(enrollment, answer)) return true;
        if (enrollment.PaymentStatus != "pending" || !ModulePayments.IsAbandoned(enrollment.EnrolledAt, now, answer.State)) return false;

        if (!await SettleAsync(enrollment, new ProviderAnswer(ProviderState.Failed, answer.Transaction))) return false;
        if (answer.State == ProviderState.Silent)
            await ModulePayments.AlertOnceAsync(_context, _ntfy, _logger, $"silence:SESS:{enrollment.Id}:{enrollment.NotchpayReference}", "Paiement de session non vérifié chez NotchPay",
                $"Session #{enrollment.SessionId}, élève #{enrollment.StudentId}, réf. {enrollment.NotchpayReference} : NotchPay ne répond pas depuis plus de 24 heures, la place est libérée. Vérifier à la main si le paiement a été encaissé.");
        return true;
    }

    private async Task<bool> CloseCancelledSeatAsync(SessionEnrollment enrollment)
    {
        var closed = await ModulePayments.LockedAsync(_context, _wallet, enrollment.Id, async () =>
        {
            await _context.Entry(enrollment).ReloadAsync();
            // Confirmée par la notification depuis la sélection : la séance n'est pas forcément annulée.
            if (enrollment.PaymentStatus != "paid"
                || !await _context.Sessions.AnyAsync(s => s.Id == enrollment.SessionId && s.Status == "cancelled")) return false;
            enrollment.PaymentStatus = "refunded";
            await _context.SaveChangesAsync();
            return true;
        });
        if (!closed) return false;
        await SyncWalletAsync(enrollment.Id);
        await RefundManuallyAsync(enrollment, await _context.Sessions.AsNoTracking().FirstAsync(s => s.Id == enrollment.SessionId));
        return true;
    }

    /// <summary>
    /// Lot 2, Module 1 : traduit le statut de l'inscription en écritures du
    /// journal (revenu enseignant à la même commission que le tutorat, §6.6).
    /// Idempotent ; rattrapé par la réconciliation en cas d'échec.
    /// </summary>
    private async Task SyncWalletAsync(int sessionEnrollmentId)
    {
        try { await _wallet.SyncSessionEnrollmentAsync(sessionEnrollmentId); }
        catch (Exception ex) { _logger.LogError(ex, "Écritures de l'inscription {EnrollmentId} non posées (réconciliation à venir)", sessionEnrollmentId); }
    }

    private async Task<TeachingSessionDto> MapToDtoAsync(Session s)
    {
        var enrollments = await _context.SessionEnrollments.AsNoTracking().Where(e => e.SessionId == s.Id).ToListAsync();
        return new TeachingSessionDto
        {
            Id = s.Id,
            PublicId = s.PublicId,
            Title = s.Title,
            Description = s.Description,
            Type = s.Type,
            Subject = s.Subject,
            Level = s.Level,
            StartDate = s.StartDate,
            EndDate = s.EndDate,
            DurationMinutes = s.DurationMinutes,
            MaxParticipants = s.MaxParticipants,
            IsFree = s.IsFree,
            PriceXaf = s.PriceXaf,
            ExternalLink = s.ExternalLink,
            Status = s.Status,
            CancellationReason = s.CancellationReason,
            EnrolledCount = enrollments.Count(e => e.PaymentStatus != "failed"),
            RevenueXaf = enrollments.Where(e => e.PaymentStatus == "paid").Sum(e => e.PriceChargedXaf ?? 0),
            TranscriptText = s.TranscriptText,
            SummaryText = s.SummaryText,
            CreatedAt = s.CreatedAt,
        };
    }
}
