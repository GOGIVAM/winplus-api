using Microsoft.EntityFrameworkCore;
using Backend.Models.Entities;

namespace Backend.Data;

/// <summary>
/// ApplicationDbContext - Entity Framework Core DbContext for the application
/// </summary>
public partial class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    // DbSets for all entities
    public DbSet<User> Users => Set<User>();
    public DbSet<Subject> Subjects => Set<Subject>();
    public DbSet<CatalogCommissionSettings> CatalogCommissionSettings => Set<CatalogCommissionSettings>();
    public DbSet<CourseContent> CourseContents => Set<CourseContent>();
    public DbSet<Enrollment> Enrollments => Set<Enrollment>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<LearningHistory> LearningHistories => Set<LearningHistory>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AnalyticsEvent> AnalyticsEvents => Set<AnalyticsEvent>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<PromoCode> PromoCodes => Set<PromoCode>();
    public DbSet<PromoCodeUsage> PromoCodeUsages => Set<PromoCodeUsage>();
    public DbSet<FavoriteCollection> FavoriteCollections => Set<FavoriteCollection>();
    public DbSet<Certificate> Certificates => Set<Certificate>();
    
    // Learning Resource entities (Exams, Quizzes, Revisions)
    public DbSet<Exam> Exams => Set<Exam>();
    public DbSet<Quiz> Quizzes => Set<Quiz>();
    public DbSet<QuizAttempt> QuizAttempts => Set<QuizAttempt>();
    public DbSet<QuizMistake> QuizMistakes => Set<QuizMistake>();
    public DbSet<Revision> Revisions => Set<Revision>();
    public DbSet<RevisionEnrollment> RevisionEnrollments => Set<RevisionEnrollment>();
    
    // Chatbot entities
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<ChatbotContext> ChatbotContexts => Set<ChatbotContext>();

    // Authentication & Security entities
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<DeviceInfo> DeviceInfos => Set<DeviceInfo>();
    public DbSet<EmailVerificationToken> EmailVerificationTokens => Set<EmailVerificationToken>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<TwoFactorToken> TwoFactorTokens => Set<TwoFactorToken>();
    public DbSet<BackupCode> BackupCodes => Set<BackupCode>();
    public DbSet<OAuthAccount> OAuthAccounts => Set<OAuthAccount>();

    // User Settings entities
    public DbSet<UserNotificationSettings> UserNotificationSettings => Set<UserNotificationSettings>();
    public DbSet<UserPrivacySettings> UserPrivacySettings => Set<UserPrivacySettings>();
    public DbSet<UserTwoFactorAuthentication> UserTwoFactorAuthentications => Set<UserTwoFactorAuthentication>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();

    // Backend Alignment entities (PricingPlans, Institutions, etc.)
    public DbSet<PricingPlan> PricingPlans => Set<PricingPlan>();
    public DbSet<Institution> Institutions => Set<Institution>();
    public DbSet<Announcement> Announcements => Set<Announcement>();
    public DbSet<Event> Events => Set<Event>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<SessionEnrollment> SessionEnrollments => Set<SessionEnrollment>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    // Forum
    public DbSet<ForumThread> ForumThreads => Set<ForumThread>();
    public DbSet<ForumPost> ForumPosts => Set<ForumPost>();
    public DbSet<ForumVote> ForumVotes => Set<ForumVote>();

    // Payment idempotency
    public DbSet<WebhookIdempotencyKey> WebhookIdempotencyKeys => Set<WebhookIdempotencyKey>();

    // Application logs
    public DbSet<ApplicationLog> ApplicationLogs => Set<ApplicationLog>();

    // Category and Learning entities
    public DbSet<Level> Levels => Set<Level>();
    public DbSet<Goal> Goals => Set<Goal>();
    public DbSet<AcademicRecord> AcademicRecords => Set<AcademicRecord>();
    // Lot 9.7b : l'entité Promotion (code mort, table vide) est supprimée au
    // profit du modèle de promotion unifié porté par PromoCode.
    public DbSet<HomePage> HomePages => Set<HomePage>();
    public DbSet<HomePageFeature> HomePageFeatures => Set<HomePageFeature>();
    public DbSet<Page> Pages => Set<Page>();

    // Journal de consommation WinAI en tokens LLM réels (Partie 8 du suivi).
    public DbSet<AiTokenUsage> AiTokenUsages => Set<AiTokenUsage>();

    // Journal de portefeuille unique (Module 1, §14 du suivi).
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<WalletTopUp> WalletTopUps => Set<WalletTopUp>();

    // Liaison parent-enfant, classes enseignant, messagerie directe
    public DbSet<ParentStudentLink> ParentStudentLinks => Set<ParentStudentLink>();
    public DbSet<TeacherStudentLink> TeacherStudentLinks => Set<TeacherStudentLink>();

    // Historique des alertes WinAI et des rapports destinés aux parents (distinct de DirectMessage/Notification)
    public DbSet<ParentAlert> ParentAlerts => Set<ParentAlert>();
    public DbSet<ParentReport> ParentReports => Set<ParentReport>();
    public DbSet<AlbumSchedule> AlbumSchedules => Set<AlbumSchedule>();

    // Mode Répétiteur (Module 1  profil et onboarding cours particuliers)
    public DbSet<TutorProfile> TutorProfiles => Set<TutorProfile>();
    public DbSet<TutorSubject> TutorSubjects => Set<TutorSubject>();
    public DbSet<TutorLevel> TutorLevels => Set<TutorLevel>();
    public DbSet<TutorSpecialty> TutorSpecialties => Set<TutorSpecialty>();
    public DbSet<TutorInterventionZone> TutorInterventionZones => Set<TutorInterventionZone>();
    public DbSet<TutorPackage> TutorPackages => Set<TutorPackage>();
    public DbSet<TutorAvailabilitySlot> TutorAvailabilitySlots => Set<TutorAvailabilitySlot>();
    public DbSet<TutorVerificationDocument> TutorVerificationDocuments => Set<TutorVerificationDocument>();
    public DbSet<TutorCvEntry> TutorCvEntries => Set<TutorCvEntry>();

    // Mode Répétiteur (Module 6  réservation de séances)
    public DbSet<TutorBooking> TutorBookings => Set<TutorBooking>();
    public DbSet<TutorRate> TutorRates => Set<TutorRate>();
    public DbSet<TutorRateModifier> TutorRateModifiers => Set<TutorRateModifier>();
    public DbSet<TutorDurationDiscount> TutorDurationDiscounts => Set<TutorDurationDiscount>();
    public DbSet<TutorBookingTopic> TutorBookingTopics => Set<TutorBookingTopic>();
    // Lot 9.3 : participants, prix de groupe, attribution de tuteur.
    public DbSet<TutorBookingParticipant> TutorBookingParticipants => Set<TutorBookingParticipant>();
    public DbSet<TutorGroupDiscount> TutorGroupDiscounts => Set<TutorGroupDiscount>();
    public DbSet<TutorAssignment> TutorAssignments => Set<TutorAssignment>();
    public DbSet<TutorAssignmentBeneficiary> TutorAssignmentBeneficiaries => Set<TutorAssignmentBeneficiary>();
    // Lot 9.4 (suivi 17.7) : engagement mensuel et ses créneaux hebdomadaires.
    public DbSet<TutorEngagement> TutorEngagements => Set<TutorEngagement>();
    public DbSet<TutorEngagementSlot> TutorEngagementSlots => Set<TutorEngagementSlot>();
    // Suivi 17.14 : changements de titulaire du portefeuille institution.
    public DbSet<InstitutionWalletHolderChange> InstitutionWalletHolderChanges => Set<InstitutionWalletHolderChange>();
    public DbSet<TutorReview> TutorReviews => Set<TutorReview>();
    // Lot 9.5 (suivi 17.11, 17.12, 17.16) : vérification pour le présentiel et signalements.
    public DbSet<TutorIdentityCheck> TutorIdentityChecks => Set<TutorIdentityCheck>();
    public DbSet<TutorIdentityFilePurge> TutorIdentityFilePurges => Set<TutorIdentityFilePurge>();
    public DbSet<TutorVerificationInterview> TutorVerificationInterviews => Set<TutorVerificationInterview>();
    public DbSet<TutorInstitutionEndorsement> TutorInstitutionEndorsements => Set<TutorInstitutionEndorsement>();
    public DbSet<InstitutionInvite> InstitutionInvites => Set<InstitutionInvite>();
    public DbSet<ClassSession> ClassSessions => Set<ClassSession>();
    public DbSet<ClassAttendance> ClassAttendance => Set<ClassAttendance>();
    public DbSet<TutorVerificationEvent> TutorVerificationEvents => Set<TutorVerificationEvent>();
    public DbSet<TutorReport> TutorReports => Set<TutorReport>();
    public DbSet<TutorRevisionSheet> TutorRevisionSheets => Set<TutorRevisionSheet>();
    public DbSet<TutorCoachingReport> TutorCoachingReports => Set<TutorCoachingReport>();
    public DbSet<MessageTemplate> MessageTemplates => Set<MessageTemplate>();
    public DbSet<ChatGroup> ChatGroups => Set<ChatGroup>();
    public DbSet<ChatGroupMember> ChatGroupMembers => Set<ChatGroupMember>();
    public DbSet<ChatGroupMessage> ChatGroupMessages => Set<ChatGroupMessage>();
    public DbSet<SectionUnlockNotification> SectionUnlockNotifications => Set<SectionUnlockNotification>();
    public DbSet<Withdrawal> Withdrawals => Set<Withdrawal>();
    public DbSet<CourseInactivityRelaunch> CourseInactivityRelaunches => Set<CourseInactivityRelaunch>();
    public DbSet<AlerteDecrochage> AlertesDecrochage => Set<AlerteDecrochage>();

    // Catalogue et achat de contenu (Module 2)
    public DbSet<TeacherClassContent> TeacherClassContents => Set<TeacherClassContent>();

    // Messagerie : archivage de conversation (Module 7)
    public DbSet<ArchivedConversation> ArchivedConversations => Set<ArchivedConversation>();

    // Devoirs et corrections (Module 4)
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<Submission> Submissions => Set<Submission>();
    public DbSet<SubmissionSimilarityDismissal> SubmissionSimilarityDismissals => Set<SubmissionSimilarityDismissal>();
    public DbSet<TeacherClass> TeacherClasses => Set<TeacherClass>();
    public DbSet<DirectMessage> DirectMessages => Set<DirectMessage>();
    public DbSet<DirectMessageReaction> DirectMessageReactions => Set<DirectMessageReaction>();

    // Exam Coach
    public DbSet<ExamCoachPlan> ExamCoachPlans => Set<ExamCoachPlan>();
    public DbSet<ExamCoachDayCompletion> ExamCoachDayCompletions => Set<ExamCoachDayCompletion>();

    // AI Feedback
    public DbSet<RecommendationFeedback> RecommendationFeedbacks => Set<RecommendationFeedback>();

    // Score history (one row per user per day)
    public DbSet<DailyScore> DailyScores => Set<DailyScore>();

    // WinAI persistent memory per student
    public DbSet<UserAIMemory> UserAIMemories => Set<UserAIMemory>();

    // Guided study sessions
    public DbSet<StudySession> StudySessions => Set<StudySession>();

    // ── Objectifs hebdomadaires & historique des téléchargements ──
    public DbSet<WeeklyGoal> WeeklyGoals => Set<WeeklyGoal>();
    public DbSet<DownloadHistory> DownloadHistories => Set<DownloadHistory>();

    // ── Forum : fils suivis ──
    public DbSet<ForumThreadFollow> ForumThreadFollows => Set<ForumThreadFollow>();

    // ── Focus Mode (sessions de concentration) ──
    public DbSet<FocusSession> FocusSessions => Set<FocusSession>();

    // ── Concours : dates officielles et inscriptions ──
    public DbSet<ConcoursEvent> ConcoursEvents => Set<ConcoursEvent>();

    // ── Module Formations ──
    public DbSet<Course> Courses => Set<Course>();
    public DbSet<CourseChannelMessage> CourseChannelMessages => Set<CourseChannelMessage>();
    public DbSet<WinAIInteractionLog> WinAIInteractionLogs => Set<WinAIInteractionLog>();
    public DbSet<CourseGamificationSettings> CourseGamificationSettings => Set<CourseGamificationSettings>();
    public DbSet<StudentCoursePoints> StudentCoursePoints => Set<StudentCoursePoints>();
    public DbSet<StudentCourseBadge> StudentCourseBadges => Set<StudentCourseBadge>();
    public DbSet<CourseCertificate> CourseCertificates => Set<CourseCertificate>();
    // Module 24 (lot 8, rattrapage 16.2) : catalogue des badges plateforme et débloqués par utilisateur.
    public DbSet<BadgeDefinition> BadgeDefinitions => Set<BadgeDefinition>();
    public DbSet<UserBadge> UserBadges => Set<UserBadge>();
    public DbSet<CourseSection> CourseSections => Set<CourseSection>();
    public DbSet<CourseLesson> CourseLessons => Set<CourseLesson>();
    public DbSet<CourseEnrollment> CourseEnrollments => Set<CourseEnrollment>();
    public DbSet<LessonProgress> LessonProgress => Set<LessonProgress>();
    public DbSet<CourseReview> CourseReviews => Set<CourseReview>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        AssignSubjectSlugs();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        AssignSubjectSlugs();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Plan UUID, lot 1 : slug décoratif des épreuves (voir Subject.Slug), quel que soit le chemin de création ou de
    /// modification. Posé à la création ; suit le titre tant que l'épreuve n'est pas publiée ; figé dès qu'elle l'est
    /// (le site retrouve l'épreuve par son PublicId, le slug n'est que décoratif).
    /// </summary>
    private void AssignSubjectSlugs()
    {
        foreach (var entry in ChangeTracker.Entries<Subject>())
        {
            var s = entry.Entity;
            if (entry.State == EntityState.Added)
            {
                if (string.IsNullOrEmpty(s.Slug)) s.Slug = Backend.Utils.Slugs.FromTitle(s.Title);
            }
            else if (entry.State == EntityState.Modified)
            {
                var unpublished = !entry.Property(x => x.IsPublished).OriginalValue && !s.IsPublished;
                if (string.IsNullOrEmpty(s.Slug)
                    || (unpublished && entry.Property(x => x.Title).IsModified))
                    s.Slug = Backend.Utils.Slugs.FromTitle(s.Title);
            }
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ── ForumThreadFollow : un suivi par utilisateur et par fil ──
        modelBuilder.Entity<ForumThreadFollow>(entity =>
        {
            entity.HasIndex(e => new { e.UserId, e.ThreadId }).IsUnique();
            entity.HasIndex(e => e.ThreadId);
            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Thread)
                  .WithMany()
                  .HasForeignKey(e => e.ThreadId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ── AcademicRecord : une moyenne par élève et par année scolaire ──
        modelBuilder.Entity<AcademicRecord>(entity =>
        {
            entity.HasIndex(e => new { e.StudentId, e.SchoolYear }).IsUnique();
            entity.HasOne(e => e.Student)
                  .WithMany()
                  .HasForeignKey(e => e.StudentId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ── TutorProfile (Mode Répétiteur) : un seul profil par utilisateur ──
        modelBuilder.Entity<TutorProfile>(entity =>
        {
            entity.HasIndex(e => e.UserId).IsUnique();
            entity.Property(e => e.HourlyRateXaf).HasColumnType("numeric(10,2)");
            entity.Property(e => e.TrialSessionPriceXaf).HasColumnType("numeric(10,2)");
            entity.HasOne(e => e.User)
                  .WithOne()
                  .HasForeignKey<TutorProfile>(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorSubject>(entity =>
        {
            entity.HasIndex(e => new { e.TutorProfileId, e.Subject }).IsUnique();
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.Subjects)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorLevel>(entity =>
        {
            entity.HasIndex(e => new { e.TutorProfileId, e.Level }).IsUnique();
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.Levels)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorCvEntry>(entity =>
        {
            entity.HasIndex(e => new { e.TutorProfileId, e.SortOrder });
            entity.Property(e => e.Kind).HasMaxLength(20);
            entity.Property(e => e.Title).HasMaxLength(150);
            entity.Property(e => e.Organization).HasMaxLength(150);
            entity.Property(e => e.Location).HasMaxLength(100);
            entity.Property(e => e.Description).HasMaxLength(600);
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.CvEntries)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorSpecialty>(entity =>
        {
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.Specialties)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorInterventionZone>(entity =>
        {
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.InterventionZones)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorPackage>(entity =>
        {
            entity.Property(e => e.TotalPriceXaf).HasColumnType("numeric(10,2)");
            // Lot 9.4 : une seule offre mensuelle par profil.
            entity.HasIndex(e => e.TutorProfileId, "UX_TutorPackages_Monthly_TutorProfileId")
                  .IsUnique().HasFilter("\"Kind\" = 'monthly'");
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.Packages)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ── Lot 9.4 : engagement mensuel (suivi 17.7) ──
        modelBuilder.Entity<TutorEngagement>(entity =>
        {
            entity.ToTable("TutorEngagements");
            entity.Property(e => e.SubtotalXaf).HasColumnType("numeric(14,2)");
            entity.Property(e => e.DiscountXaf).HasColumnType("numeric(14,2)");
            entity.Property(e => e.TotalXaf).HasColumnType("numeric(14,2)");
            entity.Property(e => e.PaymentFeeXaf).HasColumnType("numeric(14,2)");
            entity.HasIndex(e => new { e.TutorProfileId, e.Status });
            entity.HasIndex(e => e.PayerUserId);
            entity.HasIndex(e => e.BookedByUserId);
            entity.HasIndex(e => e.PayerInstitutionId);
            entity.HasIndex(e => e.NotchpayReference).IsUnique();
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorEngagementSlot>(entity =>
        {
            entity.ToTable("TutorEngagementSlots");
            entity.HasIndex(e => e.TutorEngagementId);
            entity.HasOne(e => e.TutorEngagement)
                  .WithMany(g => g.Slots)
                  .HasForeignKey(e => e.TutorEngagementId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorAvailabilitySlot>(entity =>
        {
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.AvailabilitySlots)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ── Grille tarifaire et sujets de séance (lot 9.1) ─────────────────
        modelBuilder.Entity<TutorRate>(entity =>
        {
            entity.Property(e => e.HourlyRateXaf).HasColumnType("numeric(10,2)");
            entity.HasIndex(e => e.TutorProfileId);
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.Rates)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorRateModifier>(entity =>
        {
            entity.HasIndex(e => e.TutorProfileId);
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.RateModifiers)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorDurationDiscount>(entity =>
        {
            entity.HasIndex(e => e.TutorProfileId);
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.DurationDiscounts)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorBookingTopic>(entity =>
        {
            entity.HasIndex(e => e.TutorBookingId);
            entity.HasOne(e => e.TutorBooking)
                  .WithMany(b => b.Topics)
                  .HasForeignKey(e => e.TutorBookingId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorBooking>(entity =>
        {
            entity.Property(e => e.PriceXaf).HasColumnType("numeric(10,2)");
            // Lot 9.2 : paiement par portefeuille et remboursements automatiques.
            entity.Property(e => e.PaymentFeeXaf).HasColumnType("numeric(10,2)");
            entity.Property(e => e.RefundAmountXaf).HasColumnType("numeric(10,2)");
            entity.Property(e => e.RefundFeeXaf).HasColumnType("numeric(10,2)");
            entity.Property(e => e.TutorFeeChargedXaf).HasColumnType("numeric(10,2)");
            entity.Property(e => e.TutorRetainedXaf).HasColumnType("numeric(10,2)");
            entity.HasIndex(e => e.NotchpayReference).IsUnique();
            entity.HasIndex(e => new { e.TutorProfileId, e.SessionDate });
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Student)
                  .WithMany()
                  .HasForeignKey(e => e.StudentUserId)
                  .OnDelete(DeleteBehavior.Restrict);
            // Lot 9.3 : payeur et groupe d'étude (colonnes sans contrainte FK
            // en base, comme PayerUserId au 9.2 : relations de lecture seules).
            entity.HasOne(e => e.Payer)
                  .WithMany()
                  .HasForeignKey(e => e.PayerUserId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.StudyGroup)
                  .WithMany()
                  .HasForeignKey(e => e.StudyGroupId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.PayerUserId);
            entity.HasIndex(e => e.PayerInstitutionId);
            // Lot 9.4 : séances générées par un engagement mensuel.
            entity.HasIndex(e => e.TutorEngagementId);
            entity.HasOne(e => e.TutorEngagement)
                  .WithMany(g => g.Sessions)
                  .HasForeignKey(e => e.TutorEngagementId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // ── Lot 9.3 : participants, prix de groupe, attribution ─────────────
        modelBuilder.Entity<TutorBookingParticipant>(entity =>
        {
            entity.ToTable("TutorBookingParticipants");
            entity.HasIndex(e => new { e.TutorBookingId, e.StudentUserId }).IsUnique();
            entity.HasIndex(e => e.StudentUserId);
            entity.HasOne(e => e.TutorBooking)
                  .WithMany(b => b.Participants)
                  .HasForeignKey(e => e.TutorBookingId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Student)
                  .WithMany()
                  .HasForeignKey(e => e.StudentUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TutorGroupDiscount>(entity =>
        {
            entity.ToTable("TutorGroupDiscounts");
            entity.HasIndex(e => e.TutorProfileId);
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.GroupDiscounts)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorAssignment>(entity =>
        {
            entity.ToTable("TutorAssignments");
            entity.HasIndex(e => new { e.TutorProfileId, e.Status });
            entity.HasIndex(e => e.AssignedByUserId);
            entity.HasIndex(e => e.InstitutionId);
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.AssignedBy)
                  .WithMany()
                  .HasForeignKey(e => e.AssignedByUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InstitutionWalletHolderChange>(entity =>
        {
            entity.ToTable("InstitutionWalletHolderChanges");
            entity.Property(e => e.AmountXaf).HasColumnType("numeric(14,0)");
            entity.HasIndex(e => e.InstitutionId);
            entity.HasIndex(e => new { e.InstitutionId, e.ClientRequestId }).IsUnique();
        });

        modelBuilder.Entity<TutorAssignmentBeneficiary>(entity =>
        {
            entity.ToTable("TutorAssignmentBeneficiaries");
            entity.HasIndex(e => new { e.TutorAssignmentId, e.StudentUserId }).IsUnique();
            entity.HasIndex(e => e.StudentUserId);
            entity.HasOne(e => e.TutorAssignment)
                  .WithMany(a => a.Beneficiaries)
                  .HasForeignKey(e => e.TutorAssignmentId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Student)
                  .WithMany()
                  .HasForeignKey(e => e.StudentUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TutorReview>(entity =>
        {
            // Lot 9.5 (17.16) : un seul avis par séance ET par personne
            // (participants et payeur peuvent chacun noter la même séance).
            entity.HasIndex(e => new { e.TutorBookingId, e.StudentUserId }, "UX_TutorReviews_Booking_Author").IsUnique();
            // 17.17 : un seul avis par séance et par institution payeuse.
            entity.HasIndex(e => new { e.TutorBookingId, e.ReviewerInstitutionId }, "UX_TutorReviews_Booking_Institution")
                  .IsUnique().HasFilter("\"ReviewerInstitutionId\" IS NOT NULL");
            entity.HasIndex(e => e.TutorBookingId);
            entity.HasIndex(e => e.TutorProfileId);
            entity.HasOne(e => e.TutorBooking)
                  .WithMany()
                  .HasForeignKey(e => e.TutorBookingId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Student)
                  .WithMany()
                  .HasForeignKey(e => e.StudentUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        // ── Lot 9.5 : vérification pour le présentiel, signalements ─────────
        modelBuilder.Entity<TutorIdentityCheck>(entity =>
        {
            entity.ToTable("TutorIdentityChecks");
            entity.HasIndex(e => new { e.TutorProfileId, e.Status });
            entity.HasIndex(e => new { e.Status, e.SubmittedAt });
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorIdentityFilePurge>(entity =>
        {
            // 17.17 : fichiers d'identité d'un compte supprimé, purgés à leur échéance normale.
            entity.ToTable("TutorIdentityFilePurges");
            entity.HasIndex(e => e.FileRef).IsUnique();
        });

        modelBuilder.Entity<TutorVerificationInterview>(entity =>
        {
            entity.ToTable("TutorVerificationInterviews");
            entity.HasIndex(e => new { e.TutorProfileId, e.Status });
            entity.HasIndex(e => new { e.Status, e.RequestedAt });
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // Invitations nominatives d'élèves (03/12/2026, SQL_InstitutionInvites.sql).
        modelBuilder.Entity<InstitutionInvite>(entity =>
        {
            entity.ToTable("InstitutionInvites");
            entity.HasIndex(e => e.Code).IsUnique();
            entity.HasIndex(e => e.InstitutionId);
            entity.HasOne(e => e.Institution).WithMany().HasForeignKey(e => e.InstitutionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<InstitutionInvite>().HasPublicId();

        // Séances et appel (03/12/2026, SQL_ClassSessions.sql).
        modelBuilder.Entity<ClassSession>(entity =>
        {
            entity.ToTable("ClassSessions");
            entity.HasIndex(e => new { e.StudyGroupId, e.StartsAt });
            entity.HasIndex(e => e.InstitutionId);
            entity.HasOne(e => e.StudyGroup).WithMany().HasForeignKey(e => e.StudyGroupId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ClassSession>().HasPublicId();
        modelBuilder.Entity<ClassAttendance>(entity =>
        {
            entity.ToTable("ClassAttendance");
            entity.HasIndex(e => new { e.ClassSessionId, e.StudentId }).IsUnique();
            entity.HasIndex(e => e.StudentId);
            entity.HasOne(e => e.Session).WithMany(s => s.Attendance).HasForeignKey(e => e.ClassSessionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorInstitutionEndorsement>(entity =>
        {
            entity.ToTable("TutorInstitutionEndorsements");
            entity.HasIndex(e => new { e.TutorProfileId, e.Status });
            entity.HasIndex(e => e.InstitutionId);
            // Une seule caution active par tuteur et par institution.
            entity.HasIndex(e => new { e.TutorProfileId, e.InstitutionId }, "UX_TutorInstitutionEndorsements_Active")
                  .IsUnique().HasFilter("\"Status\" = 'active'");
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Institution)
                  .WithMany()
                  .HasForeignKey(e => e.InstitutionId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TutorVerificationEvent>(entity =>
        {
            entity.ToTable("TutorVerificationEvents");
            entity.HasIndex(e => new { e.TutorProfileId, e.CreatedAt });
        });

        modelBuilder.Entity<TutorReport>(entity =>
        {
            entity.ToTable("TutorReports");
            entity.HasIndex(e => new { e.TutorProfileId, e.CreatedAt });
            entity.HasIndex(e => e.Status);
            // Un seul signalement par séance et par personne (17.16).
            entity.HasIndex(e => new { e.TutorBookingId, e.ReporterUserId }, "UX_TutorReports_Booking_Reporter").IsUnique();
            entity.HasOne(e => e.TutorProfile)
                  .WithMany()
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.TutorBooking)
                  .WithMany()
                  .HasForeignKey(e => e.TutorBookingId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Reporter)
                  .WithMany()
                  .HasForeignKey(e => e.ReporterUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CourseChannelMessage>(entity =>
        {
            entity.HasIndex(e => e.CourseId);
            entity.HasOne(e => e.Course)
                  .WithMany()
                  .HasForeignKey(e => e.CourseId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Sender)
                  .WithMany()
                  .HasForeignKey(e => e.SenderUserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WinAIInteractionLog>(entity =>
        {
            entity.HasIndex(e => e.CourseId);
            entity.HasOne(e => e.Course)
                  .WithMany()
                  .HasForeignKey(e => e.CourseId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CourseGamificationSettings>(entity =>
        {
            entity.HasIndex(e => e.CourseId).IsUnique();
            entity.HasOne(e => e.Course).WithMany().HasForeignKey(e => e.CourseId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StudentCoursePoints>(entity =>
        {
            entity.HasIndex(e => new { e.CourseId, e.UserId }).IsUnique();
        });

        modelBuilder.Entity<StudentCourseBadge>(entity =>
        {
            entity.HasIndex(e => new { e.CourseId, e.UserId, e.BadgeType }).IsUnique();
        });

        modelBuilder.Entity<CourseCertificate>(entity =>
        {
            entity.HasIndex(e => e.VerificationCode).IsUnique();
            entity.HasIndex(e => new { e.CourseId, e.UserId }).IsUnique();
            entity.HasOne(e => e.Course).WithMany().HasForeignKey(e => e.CourseId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TutorVerificationDocument>(entity =>
        {
            entity.HasIndex(e => new { e.Status, e.SubmittedAt });
            entity.HasOne(e => e.TutorProfile)
                  .WithMany(t => t.VerificationDocuments)
                  .HasForeignKey(e => e.TutorProfileId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<User>()
                  .WithMany()
                  .HasForeignKey(e => e.ReviewedByUserId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // ── TeacherClassContent (Module 2, US-CAT-04) ─────────────────────
        modelBuilder.Entity<TeacherClassContent>(entity =>
        {
            entity.HasIndex(e => new { e.TeacherClassId, e.SubjectId }).IsUnique();
            entity.HasOne(e => e.TeacherClass)
                  .WithMany()
                  .HasForeignKey(e => e.TeacherClassId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                  .WithMany()
                  .HasForeignKey(e => e.SubjectId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ArchivedConversation>(entity =>
        {
            entity.HasIndex(e => new { e.UserId, e.OtherUserId }).IsUnique();
            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ── Assignment / Submission (Module 4  Corrections) ───────────────
        modelBuilder.Entity<Assignment>(entity =>
        {
            entity.Property(e => e.MaxScore).HasColumnType("numeric(5,2)");
            entity.HasOne(e => e.Teacher)
                  .WithMany()
                  .HasForeignKey(e => e.TeacherId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.TeacherClass)
                  .WithMany()
                  .HasForeignKey(e => e.TeacherClassId)
                  .OnDelete(DeleteBehavior.Cascade);
            // Module 11 : quiz/épreuve assigné (null = devoir libre classique).
            entity.HasOne(e => e.Quiz)
                  .WithMany()
                  .HasForeignKey(e => e.QuizId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Submission>(entity =>
        {
            entity.Property(e => e.Score).HasColumnType("numeric(5,2)");
            entity.HasIndex(e => new { e.AssignmentId, e.StudentId }).IsUnique();
            entity.HasIndex(e => e.Status);
            entity.HasOne(e => e.Assignment)
                  .WithMany(a => a.Submissions)
                  .HasForeignKey(e => e.AssignmentId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Student)
                  .WithMany()
                  .HasForeignKey(e => e.StudentId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SubmissionSimilarityDismissal>(entity =>
        {
            entity.HasIndex(e => new { e.SubmissionAId, e.SubmissionBId }).IsUnique();
        });

        // ── SessionEnrollment (Module 5) ────────────────────────────────────
        modelBuilder.Entity<SessionEnrollment>(entity =>
        {
            entity.Property(e => e.PriceChargedXaf).HasColumnType("numeric(10,2)");
            entity.HasIndex(e => new { e.SessionId, e.StudentId }).IsUnique();
            entity.HasOne(e => e.Session)
                  .WithMany(s => s.Enrollments)
                  .HasForeignKey(e => e.SessionId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Student)
                  .WithMany()
                  .HasForeignKey(e => e.StudentId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ── Subject.AuthorUserId (Module 2, US-CAT-01/02) ─────────────────
        modelBuilder.Entity<Subject>(entity =>
        {
            entity.HasOne(e => e.Author)
                  .WithMany()
                  .HasForeignKey(e => e.AuthorUserId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        // ── WeeklyGoal : un objectif par utilisateur et par semaine ──
        modelBuilder.Entity<WeeklyGoal>(entity =>
        {
            entity.HasIndex(e => new { e.UserId, e.WeekStart }).IsUnique();
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // ── DownloadHistory : une ligne par téléchargement d'épreuve ──
        modelBuilder.Entity<DownloadHistory>(entity =>
        {
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });
            entity.HasIndex(e => e.SubjectId);
            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                  .WithMany()
                  .HasForeignKey(e => e.SubjectId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure User entity
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.CognitoId).IsRequired(false).HasMaxLength(255);
            entity.Property(e => e.Email).IsRequired().HasMaxLength(255);
            entity.Property(e => e.FirstName).HasMaxLength(100);
            entity.Property(e => e.LastName).HasMaxLength(100);
            entity.Property(e => e.Bio).HasMaxLength(1000);
            entity.Property(e => e.TeachingSubjects).HasColumnType("text[]");
            entity.Property(e => e.TeachingLevels).HasColumnType("text[]");
            // Décision 15.3 : date pure (pas d'heure), cohérent avec son usage
            // (calcul d'âge/minorité), jamais de fuseau horaire à gérer.
            entity.Property(e => e.DateOfBirth).HasColumnType("date");
            entity.HasIndex(e => e.CognitoId).IsUnique().HasFilter("\"CognitoId\" IS NOT NULL");
            entity.HasIndex(e => e.Email).IsUnique();
        });

        // Configure Subject entity
        modelBuilder.Entity<Subject>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Description).HasMaxLength(2000);
            entity.Property(e => e.Category).HasMaxLength(100);
            entity.Property(e => e.Level).HasMaxLength(255);
            entity.Property(e => e.Price).HasPrecision(10, 2);
            entity.Property(e => e.AverageRating).HasPrecision(3, 2);
            entity.HasMany(e => e.Contents)
                .WithOne(c => c.Subject)
                .HasForeignKey(c => c.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure CourseContent entity
        modelBuilder.Entity<CourseContent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Description).HasMaxLength(2000);
            entity.HasOne(e => e.Subject)
                .WithMany(s => s.Contents)
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure Enrollment entity
        modelBuilder.Entity<Enrollment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ProgressPercentage).HasPrecision(5, 2);
            entity.HasOne(e => e.User)
                .WithMany(u => u.Enrollments)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                .WithMany(s => s.Enrollments)
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);
            // Module 21 : filtré aux lignes actives, pour qu'une réinscription
            // après désinscription logique (IsDeleted = true sur l'ancienne
            // ligne) ne se heurte plus à l'unicité — la réactivation de la
            // ligne existante (EnrollmentService.EnrollUserAsync) reste le
            // chemin normal, ce filtre est un filet de sécurité pour toute
            // écriture qui ne passerait pas par ce chemin.
            entity.HasIndex(e => new { e.UserId, e.SubjectId })
                .IsUnique()
                .HasFilter("\"IsDeleted\" = false");
        });

        // Configure CartItem entity
        modelBuilder.Entity<CartItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Price).HasPrecision(10, 2);
            entity.Property(e => e.DeviceId).HasMaxLength(200);
            entity.HasOne(e => e.User)
                .WithMany(u => u.CartItems)
                .HasForeignKey(e => e.UserId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                .WithMany(s => s.CartItems)
                .HasForeignKey(e => e.SubjectId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Cascade);
            // B1 (achat de formation) : même principe que Subject ci-dessus
            // panier vidé de la ligne si la formation est supprimée.
            entity.HasOne(e => e.Course)
                .WithMany()
                .HasForeignKey(e => e.CourseId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Cascade);
            // UserId et DeviceId sont mutuellement exclusifs (voir CartItem.cs) : deux
            // index uniques séparés plutôt qu'un seul, Postgres traitant NULL comme
            // distinct dans un index unique (plusieurs lignes UserId=null coexistent
            // sans le violer), donc le premier index ne protège pas le panier anonyme.
            // Filtrées sur IS NOT NULL en plus de UserId/DeviceId : Subject.Id et
            // Course.Id partagent le même espace de numérotation applicatif mais
            // sont des entités distinctes, l'unicité doit donc porter séparément
            // sur chaque paire (identifiant, UserId/DeviceId).
            entity.HasIndex(e => new { e.UserId, e.SubjectId }).IsUnique()
                .HasFilter("\"UserId\" IS NOT NULL AND \"SubjectId\" IS NOT NULL");
            entity.HasIndex(e => new { e.DeviceId, e.SubjectId }).IsUnique()
                .HasFilter("\"DeviceId\" IS NOT NULL AND \"SubjectId\" IS NOT NULL");
            entity.HasIndex(e => new { e.UserId, e.CourseId }).IsUnique()
                .HasFilter("\"UserId\" IS NOT NULL AND \"CourseId\" IS NOT NULL");
            entity.HasIndex(e => new { e.DeviceId, e.CourseId }).IsUnique()
                .HasFilter("\"DeviceId\" IS NOT NULL AND \"CourseId\" IS NOT NULL");
        });

        // Configure Order entity
        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OrderNumber).IsRequired().HasMaxLength(50);
            entity.Property(e => e.TotalAmount).HasPrecision(12, 2);
            entity.Property(e => e.Status).HasMaxLength(50);
            entity.Property(e => e.PaymentMethod).HasMaxLength(50);
            entity.HasOne(e => e.User)
                .WithMany(u => u.Orders)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.OrderNumber).IsUnique();
        });

        // Configure OrderItem entity
        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.PriceAtPurchase).HasPrecision(10, 2);
            entity.HasOne(e => e.Order)
                .WithMany(o => o.Items)
                .HasForeignKey(e => e.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                .WithMany()
                .HasForeignKey(e => e.SubjectId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
            // B1 (achat de formation) : la colonne et la FK existent déjà en
            // base (SQL_FixOrderItemsMissingColumns.sql, ON DELETE SET NULL)
            // mais n'étaient jamais déclarées ici  EF les découvrait par
            // convention (propriété CourseId + navigation Course), déclarées
            // explicitement pour que le comportement de suppression soit
            // garanti identique à celui déjà posé en base.
            entity.HasOne(e => e.Course)
                .WithMany()
                .HasForeignKey(e => e.CourseId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Configure Favorite entity
        modelBuilder.Entity<Favorite>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.User)
                .WithMany(u => u.Favorites)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                .WithMany(s => s.Favorites)
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.UserId, e.SubjectId }).IsUnique();
        });

        // Configure LearningHistory entity
        modelBuilder.Entity<LearningHistory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ActivityType).HasMaxLength(50);
            entity.Property(e => e.QuizScore).HasPrecision(5, 2);
            entity.HasOne(e => e.User)
                .WithMany(u => u.LearningHistories)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                .WithMany(s => s.LearningHistories)
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Content)
                .WithMany(c => c.LearningHistories)
                .HasForeignKey(e => e.ContentId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Configure Notification entity
        modelBuilder.Entity<Notification>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Message).IsRequired().HasMaxLength(2000);
            entity.Property(e => e.Type).HasMaxLength(50);
            entity.Property(e => e.RelatedEntityType).HasMaxLength(50);
            entity.HasOne(e => e.User)
                .WithMany(u => u.Notifications)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure Payment entity
        modelBuilder.Entity<Payment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OrderId).IsRequired();
            entity.Property(e => e.Amount).HasPrecision(12, 2).IsRequired();
            entity.Property(e => e.Currency).HasMaxLength(3).IsRequired();
            entity.Property(e => e.Status).HasMaxLength(50).IsRequired();
            entity.Property(e => e.PaymentMethod).HasMaxLength(100);
            entity.Property(e => e.TransactionId).HasMaxLength(255);
            entity.HasOne(e => e.User)
                .WithMany(u => u.Payments)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Order)
                .WithMany(o => o.Payments)
                .HasForeignKey(e => e.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.TransactionId).IsUnique().IsUnique(false);
        });

        // Configure AnalyticsEvent entity
        modelBuilder.Entity<AnalyticsEvent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EventType).IsRequired().HasMaxLength(100);
            entity.Property(e => e.EventName).IsRequired().HasMaxLength(255);
            entity.Property(e => e.EventCategory).HasMaxLength(100);
            entity.Property(e => e.IpAddress).HasMaxLength(45);
            entity.Property(e => e.EventData).HasColumnType("jsonb");
            entity.HasOne(e => e.User)
                .WithMany(u => u.AnalyticsEvents)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Configure PromoCode entity
        modelBuilder.Entity<PromoCode>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Code).IsRequired().HasMaxLength(50);
            entity.Property(e => e.DiscountType).IsRequired().HasMaxLength(50);
            entity.Property(e => e.DiscountValue).IsRequired().HasPrecision(10, 2);
            entity.Property(e => e.MinimumPurchase).HasPrecision(10, 2);
            entity.Property(e => e.MaximumDiscount).HasPrecision(10, 2);
            entity.Property(e => e.ApplicableSubjectIds).HasColumnType("jsonb");
            entity.Property(e => e.IsActive).IsRequired().HasDefaultValue(true);
            entity.HasIndex(e => e.Code).IsUnique();
            entity.HasIndex(e => e.IsActive);
            entity.HasIndex(e => new { e.ValidFrom, e.ValidUntil });
            entity.HasOne(e => e.Creator)
                .WithMany(u => u.CreatedPromoCodes)
                .HasForeignKey(e => e.CreatedBy)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasMany(e => e.Usages)
                .WithOne(u => u.PromoCode)
                .HasForeignKey(u => u.PromoCodeId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure PromoCodeUsage entity
        modelBuilder.Entity<PromoCodeUsage>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.DiscountAmount).HasPrecision(10, 2);
            entity.HasIndex(e => e.PromoCodeId);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.OrderId);
            entity.HasOne(e => e.PromoCode)
                .WithMany(p => p.Usages)
                .HasForeignKey(e => e.PromoCodeId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany(u => u.PromoCodeUsages)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure FavoriteCollection entity
        modelBuilder.Entity<FavoriteCollection>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.Color).HasMaxLength(20);
            entity.Property(e => e.Icon).HasMaxLength(50);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => new { e.Name, e.UserId }).IsUnique();
            entity.HasOne(e => e.User)
                .WithMany(u => u.FavoriteCollections)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Favorites)
                .WithOne(f => f.Collection)
                .HasForeignKey(f => f.CollectionId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Configure Certificate entity
        modelBuilder.Entity<Certificate>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.CertificateNumber).IsRequired().HasMaxLength(100);
            // Facultatif côté modèle : des certificats anciens ont un code NULL, et une propriété
            // obligatoire faisait échouer toute lecture ("Column 'VerificationCode' is null", 500).
            entity.Property(e => e.VerificationCode).HasMaxLength(50);
            entity.Property(e => e.FileUrl).HasMaxLength(500);
            entity.Property(e => e.Grade).HasPrecision(5, 2);
            entity.HasIndex(e => e.CertificateNumber).IsUnique();
            entity.HasIndex(e => e.VerificationCode).IsUnique();
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.SubjectId);
            entity.HasIndex(e => e.EnrollmentId).IsUnique();
            entity.HasOne(e => e.User)
                .WithMany(u => u.Certificates)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                .WithMany(s => s.Certificates)
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);
            // Module 21 (décision §4.G) : un certificat déjà obtenu reste
            // acquis après désinscription — un accomplissement passé est
            // indépendant de l'inscription active. SetNull (plutôt que
            // Cascade) exige EnrollmentId nullable sur Certificate ; la
            // désinscription passe désormais par une suppression logique
            // (EnrollmentService.UnenrollAsync), donc cette relation n'est de
            // toute façon jamais effacée par une suppression physique.
            entity.HasOne(e => e.Enrollment)
                .WithOne(en => en.Certificate)
                .HasForeignKey<Certificate>(e => e.EnrollmentId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Configure Conversation entity (Chatbot)
        modelBuilder.Entity<Conversation>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Tags).HasColumnType("jsonb");
            entity.Property(e => e.Metadata).HasColumnType("jsonb");
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.IsActive);
            entity.HasIndex(e => e.LastMessageAt);
            entity.HasIndex(e => e.IsDeleted);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure Message entity (Chatbot)
        modelBuilder.Entity<Message>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Role).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Content).IsRequired();
            entity.Property(e => e.Attachments).HasColumnType("jsonb");
            entity.Property(e => e.FeedbackComment).HasMaxLength(1000);
            entity.HasIndex(e => e.ConversationId);
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.IsDeleted);
            entity.HasOne(e => e.Conversation)
                .WithMany(c => c.Messages)
                .HasForeignKey(e => e.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure ChatbotContext entity
        modelBuilder.Entity<ChatbotContext>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EducationLevel).HasMaxLength(50);
            entity.Property(e => e.Grade).HasMaxLength(50);
            entity.Property(e => e.LearningStyle).HasMaxLength(50);
            entity.Property(e => e.UserObjectives).HasColumnType("jsonb");
            entity.Property(e => e.EnrolledSubjects).HasColumnType("jsonb");
            entity.Property(e => e.RecentActivity).HasColumnType("jsonb");
            entity.Property(e => e.NavigationHistory).HasColumnType("jsonb");
            entity.Property(e => e.Preferences).HasColumnType("jsonb");
            entity.Property(e => e.Strengths).HasColumnType("jsonb");
            entity.Property(e => e.Weaknesses).HasColumnType("jsonb");
            entity.HasIndex(e => e.UserId).IsUnique();
            entity.HasOne(e => e.User)
                .WithOne()
                .HasForeignKey<ChatbotContext>(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure RefreshToken entity
        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Token).IsRequired().HasMaxLength(500);
            entity.Property(e => e.ExpiresAt).IsRequired();
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.Token).IsUnique();
            entity.HasOne(e => e.User)
                .WithMany(u => u.RefreshTokens)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure DeviceInfo entity
        modelBuilder.Entity<DeviceInfo>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserAgent).IsRequired().HasMaxLength(500);
            entity.Property(e => e.IpAddress).IsRequired().HasMaxLength(45);
            entity.Property(e => e.OsName).HasColumnName("OSName");
            entity.Property(e => e.OsVersion).HasColumnName("OSVersion");
            entity.Property(e => e.BrowserVersion).HasColumnName("BrowserVersion");
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => new { e.UserId, e.DeviceFingerprint });
            entity.HasOne(e => e.User)
                .WithMany(u => u.DeviceInfos)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure EmailVerificationToken entity
        modelBuilder.Entity<EmailVerificationToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.VerificationCode).IsRequired().HasMaxLength(6);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => new { e.UserId, e.VerificationCode });
            entity.HasOne(e => e.User)
                .WithMany(u => u.EmailVerificationTokens)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure PasswordResetToken entity
        modelBuilder.Entity<PasswordResetToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Token).IsRequired().HasMaxLength(500);
            entity.HasIndex(e => e.Token).IsUnique();
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.User)
                .WithMany(u => u.PasswordResetTokens)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure TwoFactorToken entity
        modelBuilder.Entity<TwoFactorToken>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.UserId).IsUnique();
            entity.Property(e => e.TotpSecret).HasMaxLength(255);
            entity.HasOne(e => e.User)
                .WithOne(u => u.TwoFactorToken)
                .HasForeignKey<TwoFactorToken>(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.BackupCodes)
                .WithOne(b => b.TwoFactorToken)
                .HasForeignKey(b => b.TwoFactorTokenId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure BackupCode entity
        modelBuilder.Entity<BackupCode>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Code).IsRequired().HasMaxLength(100);
            entity.HasIndex(e => e.Code).IsUnique();
            entity.HasOne(e => e.TwoFactorToken)
                .WithMany(t => t.BackupCodes)
                .HasForeignKey(e => e.TwoFactorTokenId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure OAuthAccount entity
        modelBuilder.Entity<OAuthAccount>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Provider).IsRequired().HasMaxLength(50);
            entity.Property(e => e.ProviderUserId).IsRequired().HasMaxLength(255);
            entity.HasIndex(e => new { e.Provider, e.ProviderUserId }).IsUnique();
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.User)
                .WithMany(u => u.OAuthAccounts)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure Exam entity
        // Configure Exam entity
modelBuilder.Entity<Exam>(entity =>
{
    entity.ToTable("Exams");
    entity.HasKey(e => e.Id);
    entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
    entity.Property(e => e.Description).HasMaxLength(2000);
    entity.Property(e => e.ExamType).IsRequired().HasMaxLength(100);
    entity.Property(e => e.Year).IsRequired();
    entity.Property(e => e.Category).HasColumnName("Category").HasMaxLength(100);
    entity.Property(e => e.DurationMinutes).HasColumnName("Duration");
    entity.Property(e => e.DocumentUrl).HasColumnName("DocumentUrl").HasMaxLength(500);
    entity.Property(e => e.DownloadCount).HasColumnName("DownloadCount");
    entity.Property(e => e.Difficulty).HasMaxLength(50);
    entity.Property(e => e.Session).HasMaxLength(50);
    entity.Property(e => e.Level).HasMaxLength(100);
    entity.Property(e => e.CorrectionUrl).HasMaxLength(500);
    entity.HasIndex(e => e.ExamType);
    entity.HasIndex(e => e.Category);
    entity.HasIndex(e => e.Year);
    entity.HasIndex(e => new { e.ExamType, e.Category, e.Year });
    entity.HasOne(e => e.SubjectReference)
        .WithMany(s => s.Exams)
        .HasForeignKey(e => e.SubjectId)
        .OnDelete(DeleteBehavior.SetNull);
});

        // Configure Quiz entity
        modelBuilder.Entity<Quiz>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Description).HasMaxLength(2000);
            entity.Property(e => e.Subject).IsRequired().HasMaxLength(100);
            entity.Property(e => e.QuestionsJson).IsRequired().HasColumnType("jsonb");
            entity.Property(e => e.AverageScore).HasPrecision(5, 2);
            entity.Property(e => e.DifficultyFeedback).HasMaxLength(500);
            entity.HasIndex(e => e.Subject);
            entity.HasIndex(e => e.IsAIGenerated);
            entity.HasIndex(e => e.CreatedByUserId);
            entity.HasOne(e => e.Subject_Reference)
                .WithMany(s => s.Quizzes)
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Exam_Reference)
                .WithMany(ex => ex.Quizzes)
                .HasForeignKey(e => e.ExamId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.CreatedByUser)
                .WithMany() // Pas de back-reference : miroir de Revision.CreatedByUser
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasMany(e => e.Attempts_Collection)
                .WithOne(a => a.Quiz)
                .HasForeignKey(a => a.QuizId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure QuizAttempt entity
        modelBuilder.Entity<QuizAttempt>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.UserAnswersJson).IsRequired().HasColumnType("jsonb");
            entity.Property(e => e.Score).HasPrecision(5, 2);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.QuizId);
            entity.HasIndex(e => new { e.UserId, e.QuizId, e.AttemptNumber });
            entity.HasOne(e => e.User)
                .WithMany(u => u.QuizAttempts)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Quiz)
                .WithMany(q => q.Attempts_Collection)
                .HasForeignKey(e => e.QuizId)
                .OnDelete(DeleteBehavior.Cascade);
            // Module 11 : tentative rattachée à une assignation de classe (null = jeu libre catalogue).
            entity.HasOne(e => e.Assignment)
                .WithMany()
                .HasForeignKey(e => e.AssignmentId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Configure Revision entity
        modelBuilder.Entity<Revision>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Description).HasMaxLength(2000);
            entity.Property(e => e.Subject).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(50);
            entity.Property(e => e.ImprovedScore).HasPrecision(5, 2);
            entity.Property(e => e.ContentFeedback).HasMaxLength(500);
            entity.HasIndex(e => e.Subject);
            entity.HasIndex(e => e.Type);
            entity.HasIndex(e => new { e.SubjectId, e.Status });
            entity.HasOne(e => e.Subject_Reference)
                .WithMany(s => s.Revisions)
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.Exam_Reference)
                .WithMany(ex => ex.Revisions)
                .HasForeignKey(e => e.ExamId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.CreatedByUser)
                .WithMany() // No back-reference
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Configure RevisionEnrollment entity
        modelBuilder.Entity<RevisionEnrollment>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OriginalScore).HasPrecision(5, 2);
            entity.Property(e => e.ProgressPercentage).HasPrecision(5, 2);
            entity.Property(e => e.FinalScore).HasPrecision(5, 2);
            entity.Property(e => e.ScoreImprovement).HasPrecision(5, 2);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.RevisionId);
            entity.HasIndex(e => new { e.UserId, e.RevisionId }).IsUnique();
            entity.HasIndex(e => new { e.UserId, e.Status });
            entity.HasOne(e => e.User)
                .WithMany(u => u.RevisionEnrollments)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Revision)
                .WithMany(r => r.UserEnrollments)
                .HasForeignKey(e => e.RevisionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.AssociatedLearningHistory)
                .WithMany() // No back-reference
                .HasForeignKey(e => e.AssociatedLearningHistoryId)
                .OnDelete(DeleteBehavior.SetNull);
        });
        // Configure UserNotificationSettings entity
        modelBuilder.Entity<UserNotificationSettings>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.UserId).IsUnique();
            entity.HasOne(e => e.User)
                .WithOne()
                .HasForeignKey<UserNotificationSettings>(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure UserPrivacySettings entity
        modelBuilder.Entity<UserPrivacySettings>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.UserId).IsUnique();
            entity.HasOne(e => e.User)
                .WithOne()
                .HasForeignKey<UserPrivacySettings>(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure UserTwoFactorAuthentication entity
        modelBuilder.Entity<UserTwoFactorAuthentication>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.UserId).IsUnique();
            entity.HasOne(e => e.User)
                .WithOne()
                .HasForeignKey<UserTwoFactorAuthentication>(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure UserSession entity
        modelBuilder.Entity<UserSession>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => e.DeviceName);
            entity.HasOne(e => e.User)
                .WithMany(u => u.Sessions)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure PricingPlan entity
        modelBuilder.Entity<PricingPlan>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Price).HasPrecision(10, 2);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Category).HasMaxLength(50);
            entity.Property(e => e.Currency).HasMaxLength(3);
            entity.Property(e => e.BillingPeriod).HasMaxLength(50);
        });



        // Configure Institution entity
        modelBuilder.Entity<Institution>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Country).HasMaxLength(100);
        });

        // Configure Announcement entity
        modelBuilder.Entity<Announcement>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Content).IsRequired();
        });

        // Configure Event entity
        modelBuilder.Entity<Event>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
        });

        // Configure Session entity
        modelBuilder.Entity<Session>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.PriceXaf).HasColumnType("numeric(10,2)");
        });

        // Configure Subscription entity
        modelBuilder.Entity<Subscription>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.UserId);
            entity.HasOne(e => e.User)
                .WithMany(u => u.Subscriptions)
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.PricingPlan)
                .WithMany()
                .HasForeignKey(e => e.PricingPlanId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Configure ForumThread entity
        modelBuilder.Entity<ForumThread>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Content).IsRequired();
            entity.Property(e => e.Category).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Tag).HasMaxLength(100);
            entity.HasIndex(e => e.Category).HasDatabaseName("idx_forum_threads_category");
            entity.HasIndex(e => e.UserId).HasDatabaseName("idx_forum_threads_user");
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Posts)
                .WithOne(p => p.Thread)
                .HasForeignKey(p => p.ThreadId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure ForumPost entity
        modelBuilder.Entity<ForumPost>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Content).IsRequired();
            entity.HasIndex(e => e.ThreadId).HasDatabaseName("idx_forum_posts_thread");
            entity.HasIndex(e => e.UserId).HasDatabaseName("idx_forum_posts_user");
            entity.HasOne(e => e.Thread)
                .WithMany(t => t.Posts)
                .HasForeignKey(e => e.ThreadId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Votes)
                .WithOne(v => v.Post)
                .HasForeignKey(v => v.PostId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure ForumVote entity  contrainte unique (PostId, UserId)
        modelBuilder.Entity<ForumVote>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(10);
            entity.HasIndex(e => new { e.PostId, e.UserId })
                .IsUnique()
                .HasDatabaseName("uq_forum_votes_post_user");
            entity.HasOne(e => e.Post)
                .WithMany(p => p.Votes)
                .HasForeignKey(e => e.PostId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure WebhookIdempotencyKey entity
        modelBuilder.Entity<WebhookIdempotencyKey>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EventId).IsRequired().HasMaxLength(255);
            entity.Property(e => e.Provider).IsRequired().HasMaxLength(50);
            entity.Property(e => e.EventType).HasMaxLength(50);
            entity.HasIndex(e => new { e.EventId, e.Provider }).IsUnique();
        });

        // Configure ApplicationLog entity
        modelBuilder.Entity<ApplicationLog>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Level).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Category).HasMaxLength(200);
            entity.Property(e => e.Message).IsRequired();
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.IsResolved);
            entity.HasIndex(e => e.Level);
        });

        // Liaison parent-enfant
        // Journal de consommation WinAI (Partie 8.1/8.7). L'index unique
        // (UserId, ClientMessageId) EST la garantie d'idempotence : deux
        // chemins concurrents pour le même message utilisateur ne peuvent pas
        // créer deux lignes, la seconde insertion échoue en base.
        modelBuilder.Entity<AiTokenUsage>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.UserId, e.ClientMessageId }).IsUnique();
            entity.HasIndex(e => new { e.UserId, e.CreatedAt });
            entity.Property(e => e.AttemptId).HasMaxLength(32);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Journal de portefeuille (Module 1, §14 du suivi). L'index unique sur
        // IdempotencyKey EST la garde contre le rejeu d'un événement. Aucune
        // clé étrangère vers Users : le journal est un registre, il ne suit pas
        // le cycle de vie du compte (une suppression ne doit rien effacer).
        modelBuilder.Entity<WalletTransaction>(entity =>
        {
            entity.ToTable("WalletTransactions");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Amount).HasColumnType("numeric(14,0)");
            entity.HasIndex(e => e.IdempotencyKey).IsUnique();
            entity.HasIndex(e => new { e.OwnerType, e.OwnerId, e.Status });
            entity.HasIndex(e => new { e.OwnerId, e.OccurredAt });
            entity.HasIndex(e => new { e.SourceType, e.SourceId });
            entity.HasIndex(e => e.ReversesEntryId).IsUnique();
        });

        // Recharge de portefeuille (Module 3) : intention structurée liée à la
        // commande porteuse du paiement NotchPay.
        modelBuilder.Entity<WalletTopUp>(entity =>
        {
            entity.ToTable("WalletTopUps");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.AmountXaf).HasColumnType("numeric(14,0)");
            entity.HasIndex(e => e.OrderId).IsUnique();
            entity.HasIndex(e => new { e.UserId, e.ClientRequestId }).IsUnique();
        });

        modelBuilder.Entity<ParentStudentLink>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ParentId);
            entity.HasIndex(e => e.StudentId);
            entity.HasIndex(e => new { e.ParentId, e.StudentId }).IsUnique();
            entity.HasOne(e => e.Parent)
                .WithMany()
                .HasForeignKey(e => e.ParentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Student)
                .WithMany()
                .HasForeignKey(e => e.StudentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Alertes WinAI destinées aux parents (historique  calcul à la volée jusqu'ici)
        modelBuilder.Entity<ParentAlert>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Type).IsRequired().HasMaxLength(30);
            entity.Property(e => e.Severity).IsRequired().HasMaxLength(10).HasDefaultValue("Low");
            entity.Property(e => e.Content).IsRequired();
            entity.Property(e => e.IsRead).HasDefaultValue(false);
            entity.Property(e => e.DedupKey).HasMaxLength(100);
            entity.HasIndex(e => e.ParentId);
            entity.HasIndex(e => e.ChildId);
            entity.HasIndex(e => new { e.ParentId, e.ChildId, e.IsRead });
            // 14.1 : une seule ligne par évènement précis (ParentAdvisorThresholdService).
            // Partiel (WHERE DedupKey IS NOT NULL) : ne contraint pas les alertes de
            // l'ancien flux parent_alert_routes.py, qui ne renseigne jamais cette colonne.
            entity.HasIndex(e => new { e.ParentId, e.ChildId, e.Type, e.DedupKey })
                .IsUnique()
                .HasFilter("\"DedupKey\" IS NOT NULL");
            entity.HasOne(e => e.Parent)
                .WithMany()
                .HasForeignKey(e => e.ParentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Child)
                .WithMany()
                .HasForeignKey(e => e.ChildId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Rapports destinés aux parents (hebdomadaire, à la demande, capsule, album annuel)
        modelBuilder.Entity<ParentReport>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ReportType).IsRequired().HasMaxLength(20);
            entity.Property(e => e.CapsuleText).HasMaxLength(500);
            entity.Property(e => e.EmitterType).IsRequired().HasMaxLength(10).HasDefaultValue("System");
            entity.Property(e => e.IsRead).HasDefaultValue(false);
            entity.Property(e => e.IsPreviewPending).HasDefaultValue(false);
            entity.HasIndex(e => e.ParentId);
            entity.HasIndex(e => e.ChildId);
            entity.HasIndex(e => new { e.ParentId, e.ChildId, e.ReportType });
            entity.HasOne(e => e.Parent)
                .WithMany()
                .HasForeignKey(e => e.ParentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Child)
                .WithMany()
                .HasForeignKey(e => e.ChildId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Emitter)
                .WithMany()
                .HasForeignKey(e => e.EmitterId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Module 33 (lot 7) : paramétrage du déclenchement hybride de l'album de fin d'année
        modelBuilder.Entity<AlbumSchedule>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.SchoolYear).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Status).IsRequired().HasMaxLength(20).HasDefaultValue("Pending");
            entity.HasIndex(e => e.SchoolYear).IsUnique();
            entity.HasOne(e => e.CreatedByUser)
                .WithMany()
                .HasForeignKey(e => e.CreatedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.DispatchedByUser)
                .WithMany()
                .HasForeignKey(e => e.DispatchedByUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Classes enseignant
        modelBuilder.Entity<TeacherClass>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(150);
            entity.Property(e => e.Level).HasMaxLength(100);
            entity.Property(e => e.AcademicYear).HasMaxLength(20);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.HasIndex(e => e.TeacherId);
            entity.HasOne(e => e.Teacher)
                .WithMany()
                .HasForeignKey(e => e.TeacherId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Messagerie directe
        modelBuilder.Entity<DirectMessage>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Content).HasMaxLength(2000);
            entity.HasIndex(e => e.ToUserId);
            entity.HasIndex(e => e.FromUserId);
            entity.HasOne(e => e.From)
                .WithMany()
                .HasForeignKey(e => e.FromUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.To)
                .WithMany()
                .HasForeignKey(e => e.ToUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.ReplyToMessage)
                .WithMany()
                .HasForeignKey(e => e.ReplyToMessageId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DirectMessageReaction>(entity =>
        {
            entity.HasIndex(e => new { e.DirectMessageId, e.UserId }).IsUnique();
            entity.HasOne(e => e.DirectMessage)
                .WithMany(m => m.Reactions)
                .HasForeignKey(e => e.DirectMessageId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Configure ExamCoachPlan entity
        modelBuilder.Entity<ExamCoachPlan>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ExamType).IsRequired().HasMaxLength(100);
            entity.Property(e => e.PlanJson).HasColumnType("jsonb");
            entity.Property(e => e.ConfidenceScore).HasPrecision(4, 3);
            entity.Property(e => e.HoursPerDay).HasPrecision(4, 1);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => new { e.UserId, e.IsActive });
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.DayCompletions)
                .WithOne(d => d.Plan)
                .HasForeignKey(d => d.PlanId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure ExamCoachDayCompletion entity
        modelBuilder.Entity<ExamCoachDayCompletion>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.QuizScore).HasPrecision(5, 2);
            entity.HasIndex(e => e.PlanId);
            entity.HasIndex(e => new { e.PlanId, e.DayNumber }).IsUnique();
            entity.HasOne(e => e.Plan)
                .WithMany(p => p.DayCompletions)
                .HasForeignKey(e => e.PlanId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure DailyScore entity
        modelBuilder.Entity<DailyScore>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.AverageScore).HasPrecision(5, 2);
            entity.HasIndex(e => new { e.UserId, e.Date }).IsUnique();
            entity.HasIndex(e => e.UserId);
        });

        // Configure UserAIMemory entity
        modelBuilder.Entity<UserAIMemory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.MemoryType).IsRequired().HasMaxLength(50);
            entity.Property(e => e.Content).IsRequired();
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => new { e.UserId, e.MemoryType });
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure StudySession entity
        modelBuilder.Entity<StudySession>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Score).HasPrecision(5, 2);
            entity.HasIndex(e => e.UserId);
            entity.HasIndex(e => new { e.UserId, e.SubjectId });
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Subject)
                .WithMany()
                .HasForeignKey(e => e.SubjectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ── Module Formations ──────────────────────────────────────────────────
        modelBuilder.Entity<Course>(entity =>
        {
            entity.ToTable("Courses");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Slug).IsRequired().HasMaxLength(220);
            entity.Property(e => e.Price).HasColumnType("numeric(12,2)");
            entity.Property(e => e.AvgRating).HasColumnType("numeric(3,2)");
            entity.Property(e => e.Tags).HasColumnType("text[]");
            entity.Property(e => e.Requirements).HasColumnType("text[]");
            entity.Property(e => e.Objectives).HasColumnType("text[]");
            entity.HasIndex(e => e.Slug).IsUnique();
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.InstructorId);
            entity.HasOne(e => e.Instructor)
                .WithMany()
                .HasForeignKey(e => e.InstructorId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CourseSection>(entity =>
        {
            entity.ToTable("CourseSections");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(200);
            entity.HasIndex(e => new { e.CourseId, e.Position }).IsUnique();
            entity.HasOne(e => e.Course)
                .WithMany(c => c.Sections)
                .HasForeignKey(e => e.CourseId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CourseLesson>(entity =>
        {
            entity.ToTable("CourseLessons");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(200);
            entity.HasIndex(e => new { e.SectionId, e.Position }).IsUnique();
            entity.HasIndex(e => e.CourseId);
            entity.HasOne(e => e.Section)
                .WithMany(s => s.Lessons)
                .HasForeignKey(e => e.SectionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Subject>()
                .WithMany()
                .HasForeignKey(e => e.SourceSubjectId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CourseEnrollment>(entity =>
        {
            entity.ToTable("CourseEnrollments");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ProgressPercent).HasColumnType("numeric(5,2)");
            entity.HasIndex(e => new { e.UserId, e.CourseId }).IsUnique();
            entity.HasIndex(e => e.CourseId);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Course)
                .WithMany(c => c.CourseEnrollments)
                .HasForeignKey(e => e.CourseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LessonProgress>(entity =>
        {
            entity.ToTable("LessonProgress");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.UserId, e.LessonId }).IsUnique();
            entity.HasIndex(e => e.CourseId);
        });

        modelBuilder.Entity<CourseReview>(entity =>
        {
            entity.ToTable("CourseReviews");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.UserId, e.CourseId }).IsUnique();
            entity.HasIndex(e => e.CourseId);
            entity.HasOne(e => e.Course)
                .WithMany(c => c.CourseReviews)
                .HasForeignKey(e => e.CourseId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // ── Global query filters : exclure les enregistrements soft-deleted ──
        // Appliqué automatiquement à toutes les requêtes EF Core sur ces entités.
        // Utiliser .IgnoreQueryFilters() dans les requêtes admin si nécessaire.
        modelBuilder.Entity<User>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<User>().HasPublicId(); // plan UUID, lot 2b
        modelBuilder.Entity<Subject>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Subject>().HasPublicId(); // plan UUID, lot 1
        modelBuilder.Entity<Order>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Order>().HasPublicId(); // plan UUID, lot 2a
        modelBuilder.Entity<Payment>().HasPublicId(); // plan UUID, lot 2a
        modelBuilder.Entity<TutorBooking>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<TutorEngagement>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<TutorAssignment>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<TutorIdentityCheck>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<TutorVerificationInterview>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<TutorInstitutionEndorsement>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<TutorReport>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<TutorProfile>().HasPublicId(); // plan UUID, lot 3b
        modelBuilder.Entity<DirectMessage>().HasPublicId(); // plan UUID, lot 4a
        modelBuilder.Entity<MessageTemplate>().HasPublicId(); // plan UUID, lot 4a
        modelBuilder.Entity<ChatGroup>().HasPublicId(); // plan UUID, lot 4a
        modelBuilder.Entity<ChatGroupMessage>().HasPublicId(); // plan UUID, lot 4a
        modelBuilder.Entity<StudyGroup>().HasPublicId(); // plan UUID, lot 4a
        modelBuilder.Entity<Assignment>().HasPublicId(); // plan UUID, lot 4b
        modelBuilder.Entity<Session>().HasPublicId(); // plan UUID, lot 4b
        modelBuilder.Entity<TeacherMeetingSlot>().HasPublicId(); // plan UUID, lot 4b
        modelBuilder.Entity<ParentTeacherMeeting>().HasPublicId(); // plan UUID, lot 4b
        modelBuilder.Entity<VisioEnregistrement>().HasPublicId(); // plan UUID, lot 4b
        modelBuilder.Entity<ForumThread>().HasPublicId(); // plan UUID, lot 3a
        modelBuilder.Entity<ForumPost>().HasPublicId(); // plan UUID, lot 3a
        modelBuilder.Entity<Review>().HasPublicId(); // plan UUID, lot 3a
        modelBuilder.Entity<TutorReview>().HasPublicId(); // plan UUID, lot 3a
        modelBuilder.Entity<TeacherClass>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<TeacherClassContent>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<InstitutionTeacherLink>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<TeacherStudentAccessRequest>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<ClassTimetableSlot>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<ClassLogbookEntry>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<InstitutionMockExam>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<Institution>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<InstitutionLicense>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<InstitutionSeat>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<InstitutionHomework>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<InstitutionBulletin>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<InstitutionAnnouncement>().HasPublicId(); // plan UUID, lot 5
        modelBuilder.Entity<Institution>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<PricingPlan>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Announcement>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Event>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Session>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Subscription>().HasQueryFilter(e => !e.IsDeleted);
        // Module 21 (décision §4.G) : désinscription devenue une suppression
        // logique, pour que le certificat associé survive à la désinscription.
        modelBuilder.Entity<Enrollment>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Exam>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Exam>().HasPublicId(); // plan UUID, lot 1
        modelBuilder.Entity<Quiz>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Revision>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Review>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Conversation>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<Message>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<ForumThread>().HasQueryFilter(e => !e.IsDeleted);
        modelBuilder.Entity<ForumPost>().HasQueryFilter(e => !e.IsDeleted);

        // ── Entités des sprints S1→S7 (voir ApplicationDbContext.Sprints.cs) ──
        OnModelCreatingSprints(modelBuilder);

        // ── Programme d'affiliation (voir ApplicationDbContext.Affiliate.cs) ──
        OnModelCreatingAffiliate(modelBuilder);

        // ── Lot 9.7a : administration (voir ApplicationDbContext.Admin.cs) ──
        OnModelCreatingAdmin(modelBuilder);

        // ── Lot 9.7b : abonnements dynamiques (voir ApplicationDbContext.Subscriptions97b.cs) ──
        OnModelCreatingSubscriptions97b(modelBuilder);

        // ── Lot 9.6 : supports de séance WinAI (voir ApplicationDbContext.TutorSessionMaterials.cs) ──
        OnModelCreatingTutorSessionMaterials(modelBuilder);

        // ── Lot 10.3 : attribution et conversions (voir ApplicationDbContext.Marketing.cs) ──
        OnModelCreatingMarketing(modelBuilder);

        // ── Espace institution, phase 2 : annonces (voir ApplicationDbContext.InstitutionAnnouncements.cs) ──
        OnModelCreatingInstitutionAnnouncements(modelBuilder);

        // ── Espace institution, phase 2 : devoirs par classe (voir ApplicationDbContext.InstitutionHomework.cs) ──
        OnModelCreatingInstitutionHomework(modelBuilder);

        // ── Espace institution, phase 2 : bulletins (voir ApplicationDbContext.InstitutionBulletins.cs) ──
        OnModelCreatingInstitutionBulletins(modelBuilder);

        // ── Espace institution, phase 2 : examens blancs (voir ApplicationDbContext.InstitutionMockExams.cs) ──
        OnModelCreatingInstitutionMockExams(modelBuilder);

        // ── Prépa, lot 3 : concours blancs (étape 10), résultats réels (étape 11) et frais de session (étape 12), voir ApplicationDbContext.PrepaMockContests.cs, .PrepaRealResults.cs et .PrepaFees.cs ──
        OnModelCreatingPrepaMockContests(modelBuilder);
        OnModelCreatingPrepaRealResults(modelBuilder);
        OnModelCreatingPrepaFees(modelBuilder);

        // ── Cahier de textes des classes (voir ApplicationDbContext.ClassLogbook.cs) ──
        OnModelCreatingClassLogbook(modelBuilder);

        // ── Emploi du temps des classes (voir ApplicationDbContext.ClassTimetable.cs) ──
        OnModelCreatingClassTimetable(modelBuilder);
        OnModelCreatingCurriculum(modelBuilder);
        OnModelCreatingVisio(modelBuilder);
        OnModelCreatingParentFollow(modelBuilder);
        OnModelCreatingWinAiSources(modelBuilder);
        OnModelCreatingContactMessages(modelBuilder);
        OnModelCreatingWinAiProductions(modelBuilder);

        // ── Rendez-vous parent-professeur (voir ApplicationDbContext.ParentTeacherMeetings.cs) ──
        OnModelCreatingParentTeacherMeetings(modelBuilder);

        // ── Contenus bilingues fr/en (voir ApplicationDbContext.ContentTranslations.cs) ──
        OnModelCreatingContentTranslations(modelBuilder);

        // ── Écritures « une seule fois » du mobile hors ligne (voir ApplicationDbContext.ClientRequestKeys.cs) ──
        OnModelCreatingClientRequestKeys(modelBuilder);

        // ── Notes du mode École : périodes, coefficients, notes (voir ApplicationDbContext.SchoolGrades.cs) ──
        OnModelCreatingSchoolGrades(modelBuilder);

        // ── Années scolaires des établissements (voir ApplicationDbContext.SchoolYears.cs) ──
        OnModelCreatingSchoolYears(modelBuilder);
    }
}