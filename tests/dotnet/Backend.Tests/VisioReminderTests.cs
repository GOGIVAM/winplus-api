using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backend.Models.Entities;
using Backend.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Backend.Tests;

/// <summary>
/// Lot C.1 de la visio : rappel 15 minutes avant une séance en visio (tutorat en ligne confirmé, séance en direct,
/// rendez-vous parent-professeur en visio, entretien de vérification), une seule fois par séance, destinataire et
/// heure de début ; rien pour une séance annulée, en présentiel, trop lointaine ou déjà commencée.
/// </summary>
public class VisioReminderTests
{
    private const int Tutor = 701, Eleve = 702, Eleve2 = 703, Prof = 704, Inscrit = 705, Parent = 706, Agent = 707, Attente = 708;
    private static readonly DateTime Now = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    private static async Task<TestApplicationDbContext> SeedAsync()
    {
        var db = TestApplicationDbContext.Create();
        User U(int id, string role) => new() { Id = id, Email = $"u{id}@it.local", Role = role, IsActive = true, FirstName = $"U{id}", LastName = "IT" };
        db.Users.AddRange(U(Tutor, "tutor"), U(Eleve, "student"), U(Eleve2, "student"), U(Prof, "teacher"), U(Inscrit, "student"),
            U(Parent, "parent"), U(Agent, "admin"), U(Attente, "student"));
        db.TutorProfiles.Add(new TutorProfile { Id = 71, UserId = Tutor });
        await db.SaveChangesAsync();
        return db;
    }

    private static TutorBooking Booking(int id, DateTime debut, string status = "confirmed", string mode = "online") => new()
    {
        Id = id, TutorProfileId = 71, StudentUserId = Eleve, PayerUserId = Eleve, Mode = mode, Status = status, Subject = "Maths",
        SessionDate = DateOnly.FromDateTime(debut), StartTime = debut.TimeOfDay, EndTime = debut.TimeOfDay + TimeSpan.FromHours(1),
    };

    private static (Mock<INtfyService> Mock, List<(int User, string Type, string? Rel, int? Id)> Sent) Ntfy()
    {
        var sent = new List<(int, string, string?, int?)>();
        var m = new Mock<INtfyService>();
        m.Setup(x => x.PublishAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string[]?>(),
                It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>()))
            .Callback<string, string, string, string, string[]?, int?, string, string?, int?>((_, _, _, _, _, u, t, rel, id) => sent.Add((u ?? 0, t, rel, id)))
            .Returns(Task.CompletedTask);
        return (m, sent);
    }

    [Fact]
    public async Task Tutorat_en_ligne_confirme_tuteur_et_participants_prevenus_une_seule_fois()
    {
        var db = await SeedAsync();
        var b = Booking(1, Now.AddMinutes(12));
        b.Participants = new List<TutorBookingParticipant> { new() { StudentUserId = Eleve }, new() { StudentUserId = Eleve2 } };
        db.TutorBookings.Add(b);
        await db.SaveChangesAsync();
        var (ntfy, sent) = Ntfy();

        Assert.Equal(3, await VisioReminderService.RunOnceAsync(db, ntfy.Object, Now, NullLogger.Instance));
        Assert.Equal(new[] { Tutor, Eleve, Eleve2 }.OrderBy(x => x), sent.Select(s => s.User).OrderBy(x => x));
        Assert.All(sent, s => Assert.Equal(("VisioReminder", "tutorat", 1), (s.Type, s.Rel, s.Id)));

        // Passage suivant (5 min plus tard) : rien de plus, même après « redémarrage » (nouveau contexte, même base).
        Assert.Equal(0, await VisioReminderService.RunOnceAsync(db, ntfy.Object, Now.AddMinutes(5), NullLogger.Instance));
        Assert.Equal(3, db.VisioReminders.Count());
    }

    [Fact]
    public async Task Ni_trop_tot_ni_commence_ni_annule_ni_presentiel_ni_en_attente_de_paiement()
    {
        var db = await SeedAsync();
        db.TutorBookings.AddRange(
            Booking(1, Now.AddMinutes(16)),                       // trop tôt
            Booking(2, Now.AddMinutes(-1)),                       // déjà commencé
            Booking(3, Now.AddMinutes(10), status: "cancelled"),
            Booking(4, Now.AddMinutes(10), mode: "student_home"),
            Booking(5, Now.AddMinutes(10), status: "pending_payment"));
        await db.SaveChangesAsync();
        var (ntfy, sent) = Ntfy();

        Assert.Equal(0, await VisioReminderService.RunOnceAsync(db, ntfy.Object, Now, NullLogger.Instance));
        Assert.Empty(sent);
    }

    [Fact]
    public async Task Seance_deplacee_rappelee_de_nouveau()
    {
        var db = await SeedAsync();
        var b = Booking(1, Now.AddMinutes(10));
        db.TutorBookings.Add(b);
        await db.SaveChangesAsync();
        var (ntfy, sent) = Ntfy();
        await VisioReminderService.RunOnceAsync(db, ntfy.Object, Now, NullLogger.Instance);
        Assert.Equal(2, sent.Count);

        // Déplacée d'une heure : nouvelle heure de début, nouveau rappel le moment venu.
        var nouveau = Now.AddHours(1).AddMinutes(10);
        b.SessionDate = DateOnly.FromDateTime(nouveau);
        b.StartTime = nouveau.TimeOfDay;
        b.EndTime = nouveau.TimeOfDay + TimeSpan.FromHours(1);
        await db.SaveChangesAsync();
        Assert.Equal(2, await VisioReminderService.RunOnceAsync(db, ntfy.Object, Now.AddHours(1), NullLogger.Instance));
    }

    [Fact]
    public async Task Seance_en_direct_professeur_et_inscrits_valides_seulement()
    {
        var db = await SeedAsync();
        db.Sessions.AddRange(
            new Session { Id = 11, Title = "Révision Bac", Type = "live", Status = "scheduled", CreatedBy = Prof, StartDate = Now.AddMinutes(14), EndDate = Now.AddMinutes(74) },
            new Session { Id = 12, Title = "Annulée", Type = "live", Status = "cancelled", CreatedBy = Prof, StartDate = Now.AddMinutes(14), EndDate = Now.AddMinutes(74) });
        db.SessionEnrollments.AddRange(
            new SessionEnrollment { SessionId = 11, StudentId = Inscrit, PaymentStatus = "paid" },
            new SessionEnrollment { SessionId = 11, StudentId = Attente, PaymentStatus = "pending" },
            new SessionEnrollment { SessionId = 12, StudentId = Inscrit, PaymentStatus = "free" });
        await db.SaveChangesAsync();
        var (ntfy, sent) = Ntfy();

        Assert.Equal(2, await VisioReminderService.RunOnceAsync(db, ntfy.Object, Now, NullLogger.Instance));
        Assert.Equal(new[] { Prof, Inscrit }.OrderBy(x => x), sent.Select(s => s.User).OrderBy(x => x));
        Assert.All(sent, s => Assert.Equal(("seance", 11), (s.Rel, s.Id)));
    }

    [Fact]
    public async Task Rendez_vous_en_visio_et_entretien_de_verification()
    {
        var db = await SeedAsync();
        var slot = new TeacherMeetingSlot { TeacherUserId = Prof, StartsAt = Now.AddMinutes(15), DurationMinutes = 15, Mode = "visio" };
        var slotTel = new TeacherMeetingSlot { TeacherUserId = Prof, StartsAt = Now.AddMinutes(15), DurationMinutes = 15, Mode = "phone" };
        db.TeacherMeetingSlots.AddRange(slot, slotTel);
        await db.SaveChangesAsync();
        db.ParentTeacherMeetings.AddRange(
            new ParentTeacherMeeting { Id = 21, SlotId = slot.Id, TeacherUserId = Prof, ParentUserId = Parent, ChildUserId = Eleve, Status = "booked" },
            new ParentTeacherMeeting { Id = 22, SlotId = slotTel.Id, TeacherUserId = Prof, ParentUserId = Parent, ChildUserId = Eleve, Status = "booked" });
        db.TutorVerificationInterviews.Add(new TutorVerificationInterview
        {
            Id = 31, TutorProfileId = 71, Format = TutorInterviewFormats.Video, Status = TutorInterviewStatuses.Scheduled,
            ScheduledAt = Now.AddMinutes(5), DurationMinutes = 45, RoomKey = "cle", AgentUserId = Agent,
        });
        await db.SaveChangesAsync();
        var (ntfy, sent) = Ntfy();

        Assert.Equal(4, await VisioReminderService.RunOnceAsync(db, ntfy.Object, Now, NullLogger.Instance));
        Assert.Equal(new[] { Prof, Parent }.OrderBy(x => x), sent.Where(s => s.Rel == "rdv").Select(s => s.User).OrderBy(x => x));
        Assert.All(sent.Where(s => s.Rel == "rdv"), s => Assert.Equal(21, s.Id));
        Assert.Equal(new[] { Tutor, Agent }.OrderBy(x => x), sent.Where(s => s.Rel == "entretien").Select(s => s.User).OrderBy(x => x));
    }

    [Fact]
    public void Rappel_visio_coupable_dans_les_preferences()
    {
        Assert.Equal(NotificationCategory.LearningReminders, NotificationPolicy.CategoryOf("VisioReminder"));
    }
}
