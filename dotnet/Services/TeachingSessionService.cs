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
        foreach (var enrollment in session.Enrollments)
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

        var already = await _context.SessionEnrollments.AnyAsync(e => e.SessionId == sessionId && e.StudentId == studentId);
        if (already) throw new InvalidOperationException("Tu es déjà inscrit à cette session.");

        if (session.MaxParticipants.HasValue)
        {
            var count = await _context.SessionEnrollments.CountAsync(e => e.SessionId == sessionId);
            if (count >= session.MaxParticipants.Value) throw new InvalidOperationException("Cette session est complète.");
        }

        var enrollment = new SessionEnrollment { SessionId = sessionId, StudentId = studentId };

        if (session.IsFree || session.PriceXaf is not > 0)
        {
            enrollment.PaymentStatus = "free";
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.Phone))
                throw new InvalidOperationException("Numéro Mobile Money requis pour une session payante.");

            var student = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == studentId);
            var email = student?.Email ?? $"user{studentId}@winplus.cm";
            var name = $"{student?.FirstName} {student?.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(name)) name = email.Split('@')[0];
            var e164Phone = PhoneNumbers.ToE164Digits(request.Phone);
            var channel = PhoneNumbers.CameroonMobileMoneyChannel(e164Phone);

            try
            {
                var result = await _notchPay.InitiatePaymentAsync(
                    e164Phone, session.PriceXaf!.Value, sessionId,
                    $"WinPlus  {session.Title}", email, name, channel, ReferencePrefix);
                enrollment.NotchpayReference = result.Transaction?.Reference;
                enrollment.PaymentStatus = "pending";
                enrollment.PriceChargedXaf = session.PriceXaf;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Échec initiation paiement pour l'inscription session {SessionId}", sessionId);
                throw new InvalidOperationException("Impossible d'initier le paiement pour cette session.");
            }
        }

        _context.SessionEnrollments.Add(enrollment);
        await _context.SaveChangesAsync();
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

        var enrollment = await _context.SessionEnrollments
            .Include(e => e.Session)
            .FirstOrDefaultAsync(e => e.NotchpayReference == transaction.Reference);
        if (enrollment == null)
        {
            _logger.LogWarning("Inscription de session introuvable pour référence {Ref}", transaction.Reference);
            return true;
        }

        var wasAlreadyFinal = enrollment.PaymentStatus is "paid" or "refunded";
        var mapped = MapNotchPayStatus(transaction.Status);

        if (!wasAlreadyFinal && mapped == "paid")
        {
            enrollment.PaymentStatus = "paid";
            await _context.SaveChangesAsync();

            await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{enrollment.StudentId}",
                new("Inscription confirmée", "Registration confirmed"),
                new($"Ton inscription à la session « {enrollment.Session?.Title} » est confirmée.",
                    $"Your registration for the session \"{enrollment.Session?.Title}\" is confirmed."),
                userId: enrollment.StudentId, type: "SessionEnrollment");

            if (enrollment.Session != null)
                await _ntfy.PublishLocalizedAsync(_context, $"winplus-user-{enrollment.Session.CreatedBy}",
                    new("Nouvelle inscription payante", "New paid registration"),
                    new($"Un élève s'est inscrit et a payé pour « {enrollment.Session.Title} ».",
                        $"A student has registered and paid for \"{enrollment.Session.Title}\"."),
                    userId: enrollment.Session.CreatedBy, type: "SessionEnrollment");
        }
        else if (!wasAlreadyFinal && mapped == "failed")
        {
            // Paiement échoué ou expiré : la place réservée est libérée
            // (Module 30, cas limite "paiement abandonné").
            _context.SessionEnrollments.Remove(enrollment);
            await _context.SaveChangesAsync();
            return true;
        }
        else
        {
            return true;
        }

        await SyncWalletAsync(enrollment.Id);
        return true;
    }

    /// <summary>Même mapping de statut NotchPay que TutorBookingService, dupliqué (classe interne, pas de dépendance croisée).</summary>
    private static string? MapNotchPayStatus(string? status) => (status ?? string.Empty).ToLowerInvariant() switch
    {
        "complete" or "completed" or "success" or "successful" => "paid",
        "failed" or "failure" or "canceled" or "cancelled" or "rejected" or "expired" => "failed",
        _ => null,
    };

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
            EnrolledCount = enrollments.Count,
            RevenueXaf = enrollments.Where(e => e.PaymentStatus == "paid").Sum(e => e.PriceChargedXaf ?? 0),
            TranscriptText = s.TranscriptText,
            SummaryText = s.SummaryText,
            CreatedAt = s.CreatedAt,
        };
    }
}
