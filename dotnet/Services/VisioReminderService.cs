using Backend.Data;
using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Services;

/// <summary>
/// Rappel 15 minutes avant une séance en visio (lot C.1 de la visio, 20/12/2026). Toutes les 5 minutes, les séances
/// qui commencent dans les 15 prochaines minutes déclenchent une notification à chaque personne attendue dans la salle :
///   tutorat   : réservation en ligne confirmée ; le tuteur et les élèves participants ;
///   seance    : séance en direct programmée ; le professeur qui l'anime et les inscrits (gratuit ou payé) ;
///   rdv       : rendez-vous parent-professeur réservé en visio ; l'enseignant et le parent ;
///   entretien : entretien de vérification en visio programmé ; le tuteur et l'agent en charge.
/// La notification (type VisioReminder) porte le type de séance et son identifiant : le site et le mobile ouvrent
/// la salle. Un envoi par séance, destinataire et heure de début, gardé en base (VisioReminders) : pas de doublon
/// après un redémarrage, nouveau rappel si la séance est déplacée. Catégorie « rappels d'apprentissage » : coupable
/// dans les préférences de notification.
/// </summary>
public sealed class VisioReminderService : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
    /// <summary>Une séance est rappelée quand elle commence dans cet intervalle (ou moins, si elle vient d'être créée).</summary>
    public static readonly TimeSpan Avance = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CameroonOffset = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<VisioReminderService> _logger;

    public VisioReminderService(IServiceScopeFactory scopeFactory, ILogger<VisioReminderService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var ntfy = scope.ServiceProvider.GetRequiredService<INtfyService>();
                await RunOnceAsync(db, ntfy, DateTime.UtcNow, _logger, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger.LogError(ex, "VisioReminderService run failed."); }
            try { await Task.Delay(Tick, stoppingToken); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Séance à rappeler : type de salle, identifiant, titre, début (UTC) et personnes attendues.</summary>
    public sealed record SeanceARappeler(string Type, int RefId, string TitreFr, string TitreEn, DateTime Debut, IReadOnlyList<int> Destinataires);

    /// <summary>Séances en visio qui commencent entre <paramref name="nowUtc"/> et <paramref name="nowUtc"/> + 15 min.</summary>
    public static async Task<List<SeanceARappeler>> SeancesAsync(ApplicationDbContext db, DateTime nowUtc, CancellationToken ct = default)
    {
        var limite = nowUtc + Avance;
        var result = new List<SeanceARappeler>();

        // Tutorat en ligne confirmé (date et heures de la réservation lues en UTC, comme la visio et TutorBookingService).
        var jour = DateOnly.FromDateTime(nowUtc);
        var lendemain = DateOnly.FromDateTime(limite);
        var tutorats = await db.TutorBookings.AsNoTracking()
            .Where(b => b.Mode == "online" && b.Status == "confirmed" && b.SessionDate >= jour && b.SessionDate <= lendemain)
            .Select(b => new
            {
                b.Id, b.SessionDate, b.StartTime, b.Subject, b.StudentUserId,
                TutorUserId = b.TutorProfile != null ? b.TutorProfile.UserId : 0,
                Participants = b.Participants.Select(p => p.StudentUserId).ToList(),
            })
            .ToListAsync(ct);
        foreach (var b in tutorats)
        {
            var debut = b.SessionDate.ToDateTime(TimeOnly.FromTimeSpan(b.StartTime), DateTimeKind.Utc);
            if (debut <= nowUtc || debut > limite || b.TutorUserId == 0) continue;
            var eleves = b.Participants.Count > 0 ? b.Participants : new List<int> { b.StudentUserId };
            var matiere = string.IsNullOrWhiteSpace(b.Subject) ? null : b.Subject;
            result.Add(new SeanceARappeler("tutorat", b.Id,
                matiere == null ? "Séance de tutorat" : $"Tutorat : {matiere}",
                matiere == null ? "Tutoring session" : $"Tutoring: {matiere}",
                debut, eleves.Append(b.TutorUserId).Distinct().ToList()));
        }

        // Séance d'enseignement en direct.
        var seances = await db.Sessions.AsNoTracking()
            .Where(s => !s.IsDeleted && s.Type == "live" && s.Status != "cancelled" && s.CreatedBy != null
                && s.StartDate > nowUtc && s.StartDate <= limite)
            .Select(s => new { s.Id, s.Title, s.StartDate, s.CreatedBy })
            .ToListAsync(ct);
        foreach (var s in seances)
        {
            var inscrits = await db.SessionEnrollments.AsNoTracking()
                .Where(e => e.SessionId == s.Id && (e.PaymentStatus == "free" || e.PaymentStatus == "paid"))
                .Select(e => e.StudentId).Distinct().ToListAsync(ct);
            result.Add(new SeanceARappeler("seance", s.Id, s.Title, s.Title, DateTime.SpecifyKind(s.StartDate, DateTimeKind.Utc),
                inscrits.Append(s.CreatedBy!.Value).Distinct().ToList()));
        }

        // Rendez-vous parent-professeur en visio.
        var rdvs = await db.ParentTeacherMeetings.AsNoTracking()
            .Where(m => m.Status == "booked" && m.Slot != null && !m.Slot.IsDeleted && m.Slot.Mode == "visio"
                && m.Slot.StartsAt > nowUtc && m.Slot.StartsAt <= limite)
            .Select(m => new { m.Id, m.TeacherUserId, m.ParentUserId, m.Slot!.StartsAt })
            .ToListAsync(ct);
        foreach (var m in rdvs)
            result.Add(new SeanceARappeler("rdv", m.Id, "Rendez-vous parent-professeur", "Parent-teacher meeting",
                DateTime.SpecifyKind(m.StartsAt, DateTimeKind.Utc), new List<int> { m.TeacherUserId, m.ParentUserId }.Distinct().ToList()));

        // Entretien de vérification d'un tuteur en visio.
        var entretiens = await db.TutorVerificationInterviews.AsNoTracking()
            .Where(i => i.Format == TutorInterviewFormats.Video && i.Status == TutorInterviewStatuses.Scheduled && i.RoomKey != null
                && i.ScheduledAt != null && i.ScheduledAt > nowUtc && i.ScheduledAt <= limite)
            .Select(i => new { i.Id, i.ScheduledAt, i.AgentUserId, TutorUserId = i.TutorProfile != null ? i.TutorProfile.UserId : 0 })
            .ToListAsync(ct);
        foreach (var i in entretiens)
        {
            var dest = new List<int>();
            if (i.TutorUserId != 0) dest.Add(i.TutorUserId);
            if (i.AgentUserId is int agent) dest.Add(agent);
            if (dest.Count == 0) continue;
            result.Add(new SeanceARappeler("entretien", i.Id, "Entretien de vérification", "Verification interview",
                DateTime.SpecifyKind(i.ScheduledAt!.Value, DateTimeKind.Utc), dest.Distinct().ToList()));
        }

        return result;
    }

    /// <summary>Un passage : rappelle chaque séance proche à ceux qui ne l'ont pas encore reçu. Renvoie le nombre d'envois.</summary>
    public static async Task<int> RunOnceAsync(ApplicationDbContext db, INtfyService ntfy, DateTime nowUtc, ILogger logger, CancellationToken ct = default)
    {
        var seances = await SeancesAsync(db, nowUtc, ct);
        var envoyes = 0;
        foreach (var s in seances)
        {
            var deja = await db.VisioReminders.AsNoTracking()
                .Where(r => r.Type == s.Type && r.RefId == s.RefId && r.StartsAt == s.Debut)
                .Select(r => r.UserId).ToListAsync(ct);
            var aPrevenir = s.Destinataires.Where(u => !deja.Contains(u)).ToList();
            if (aPrevenir.Count == 0) continue;

            // La ligne est posée avant l'envoi : au pire un rappel perdu, jamais deux.
            foreach (var u in aPrevenir)
                db.VisioReminders.Add(new VisioReminder { Type = s.Type, RefId = s.RefId, UserId = u, StartsAt = s.Debut, SentAt = nowUtc });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex)
            {
                logger.LogWarning(ex, "Rappel visio déjà posé pour {Type} {RefId}", s.Type, s.RefId);
                db.ChangeTracker.Clear();
                continue;
            }

            var heure = (s.Debut + CameroonOffset).ToString("HH:mm");
            var minutes = Math.Max(1, (int)Math.Ceiling((s.Debut - nowUtc).TotalMinutes));
            foreach (var u in aPrevenir)
            {
                try
                {
                    await ntfy.PublishLocalizedAsync(db, $"winplus-user-{u}",
                        new($"{s.TitreFr} à {heure}", $"{s.TitreEn} at {heure}"),
                        new($"La séance en visio commence dans {minutes} min. Vérifie ton micro et ta caméra, puis entre dans la salle.",
                            $"The video session starts in {minutes} min. Check your microphone and camera, then join the room."),
                        userId: u, type: "VisioReminder", relatedEntityType: s.Type, relatedEntityId: s.RefId);
                    envoyes++;
                }
                catch (Exception ex) { logger.LogWarning(ex, "Rappel visio non envoyé à {UserId}", u); }
            }
        }
        return envoyes;
    }
}
