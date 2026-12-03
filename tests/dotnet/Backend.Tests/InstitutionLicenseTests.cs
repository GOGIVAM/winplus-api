using System;
using System.Linq;
using System.Threading.Tasks;
using Backend.Models.Entities;
using Backend.Services;
using Backend.Services.Entitlements;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Backend.Tests
{
    /// <summary>
    /// Lot 9.7b, étape 4 : licences d'établissement (tarif par volume, sièges,
    /// droits ouverts aux élèves et enseignants, part Pro 75 % du siège
    /// enseignant, essai une seule fois, renouvellement par le portefeuille,
    /// grâce puis expiration).
    /// </summary>
    public class InstitutionLicenseTests
    {
        private static readonly InMemoryDatabaseRoot Root = new();
        private readonly string _name = $"lic-{Guid.NewGuid()}";
        private const int InstitutionId = 970, InstUser = 9971, Student = 9972, Student2 = 9973, Teacher = 9974, Admin = 9975, Outsider = 9976;

        private TestApplicationDbContext Db() => TestApplicationDbContext.Create(_name, Root);

        public InstitutionLicenseTests()
        {
            using var db = Db();
            db.Institutions.Add(new Institution { Id = InstitutionId, Name = "Lycée Test", WalletOwnerUserId = InstUser });
            db.Users.AddRange(
                new User { Id = InstUser, Email = "inst@l.local", Role = "institution", InstitutionId = InstitutionId },
                new User { Id = Student, Email = "s1@l.local", Role = "student" },
                new User { Id = Student2, Email = "s2@l.local", Role = "student" },
                new User { Id = Teacher, Email = "t@l.local", Role = "teacher" },
                new User { Id = Admin, Email = "a@l.local", Role = "admin" },
                new User { Id = Outsider, Email = "o@l.local", Role = "student" });
            db.InstitutionStudents.AddRange(
                new InstitutionStudent { InstitutionId = InstitutionId, StudentId = Student, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Accepted, RespondedAt = DateTime.UtcNow },
                new InstitutionStudent { InstitutionId = InstitutionId, StudentId = Student2, IsActive = true, ConfirmationStatus = InstitutionAttachmentStatuses.Pending });
            db.InstitutionTeacherLinks.Add(new InstitutionTeacherLink { InstitutionId = InstitutionId, TeacherId = Teacher, Status = "accepted", InitiatedBy = InstUser });
            db.SaveChanges();
        }

        private static (InstitutionLicenseService Svc, WalletService Wallet, EntitlementService Ent) Services(TestApplicationDbContext db)
        {
            var ent = new EntitlementService(db, new MemoryCache(new MemoryCacheOptions()));
            var wallet = new WalletService(db, NullLogger<WalletService>.Instance);
            return (new InstitutionLicenseService(db, wallet, new PromotionService(db), ent), wallet, ent);
        }

        private static Task Credit(WalletService w, decimal amount) =>
            w.PostAsync(new WalletEntry(InstUser, WalletEntryTypes.Recharge, amount, $"inst_recharge:{Guid.NewGuid():N}", "Recharge", OwnerType: WalletOwnerTypes.Institution));

        [Fact]
        public void Policy_PricesByVolume_AndTeacherSeats()
        {
            Assert.Equal(6000, LicensePolicy.YearlyPricePerSeat(100));
            Assert.Equal(4800, LicensePolicy.YearlyPricePerSeat(400));
            Assert.Equal(3600, LicensePolicy.YearlyPricePerSeat(1500));
            Assert.Equal(3, LicensePolicy.TeacherSeatsFor(20));
            Assert.Equal(7, LicensePolicy.TeacherSeatsFor(100));
            Assert.Equal(new DateTime(2027, 7, 31, 23, 59, 59, DateTimeKind.Utc), LicensePolicy.EndFor(LicenseTerms.SchoolYear, new DateTime(2026, 10, 16, 0, 0, 0, DateTimeKind.Utc)));
        }

        [Fact]
        public async Task Purchase_DebitsInstitutionWallet_AssignsSeats_AndOpensRights()
        {
            using var db = Db();
            Subscriptions97bTestGrid.Seed(db);
            var (svc, wallet, ent) = Services(db);
            await Credit(wallet, 200_000);
            await Assert.ThrowsAsync<LicenseException>(() => svc.PurchaseAsync(InstUser, InstitutionId, 10, "year", null, false)); // < 20 sièges

            var l = await svc.PurchaseAsync(InstUser, InstitutionId, 20, "year", null, true);
            Assert.Equal(120_000, l.TotalPriceTtc);
            Assert.Equal(80_000, await wallet.GetAvailableAsync(InstUser));
            db.ChangeTracker.Clear();
            var seats = db.InstitutionSeats.Where(s => s.LicenseId == l.Id && s.ReleasedAt == null).ToList();
            Assert.Contains(seats, s => s.UserId == Student && s.Kind == SeatKinds.Student);
            Assert.Contains(seats, s => s.UserId == Teacher && s.Kind == SeatKinds.Teacher);
            Assert.DoesNotContain(seats, s => s.UserId == Student2); // rattachement non accepté

            var s1 = await ent.ComputeAsync(Student);
            Assert.True(s1.Has(EntitlementCatalog.CatalogAccess));
            Assert.True(s1.Has(EntitlementCatalog.AiExamCoach));
            Assert.Equal(LicensePolicy.StudentBonusTokens, s1.LicenseBonusTokens);

            // Siège enseignant : part du plan Pro (75 %) quand le plan personnel est inférieur.
            Assert.Equal(0.75m, await RevenueSplit.GetTeacherShareAsync(db, Teacher));
            var t = await ent.ComputeAsync(Teacher);
            Assert.Equal(10, t.Int(EntitlementCatalog.TeacherMaxClasses));
            Assert.True(t.PersonalReferenceTokens >= LicensePolicy.TeacherReferenceTokens);

            await Assert.ThrowsAsync<LicenseException>(() => svc.AssignSeatAsync(InstitutionId, SeatKinds.Student, Outsider, Admin)); // non rattaché
        }

        [Fact]
        public async Task TeacherSeat_DoesNotLowerAnExpertShare()
        {
            using var db = Db();
            var g = Subscriptions97bTestGrid.Seed(db);
            var (svc, wallet, _) = Services(db);
            await Credit(wallet, 200_000);
            Subscriptions97bTestGrid.Subscribe(db, Teacher, g["teacher-expert"], "teacher");
            await svc.PurchaseAsync(InstUser, InstitutionId, 20, "year", null, false);
            Assert.Equal(0.80m, await RevenueSplit.GetTeacherShareAsync(db, Teacher));
        }

        // 03/12/2026 (décision de Georges) : minimum et essai selon le mode, même grille de prix.
        [Fact]
        public void Policy_MinimumEtEssaiSelonLeMode()
        {
            Assert.Equal(20, LicensePolicy.MinStudentSeatsFor("ecole"));
            Assert.Equal(10, LicensePolicy.MinStudentSeatsFor("prepa"));
            Assert.Equal(5, LicensePolicy.MinStudentSeatsFor("tutorat"));
            Assert.Equal(20, LicensePolicy.MinStudentSeatsFor(null));
            Assert.Equal((30, 20, 10), (LicensePolicy.TrialSeatsFor("ecole"), LicensePolicy.TrialSeatsFor("prepa"), LicensePolicy.TrialSeatsFor("tutorat")));
            Assert.Equal(6000, LicensePolicy.YearlyPricePerSeat(5));
        }

        // 03/12/2026 (décision de Georges) : tutorat moins cher que la prépa, elle-même moins chère que l'école.
        [Fact]
        public void Policy_PrixSelonLeMode()
        {
            Assert.Equal((6000m, 4800m, 3600m), (LicensePolicy.YearlyPricePerSeat(20, "ecole"), LicensePolicy.YearlyPricePerSeat(200, "ecole"), LicensePolicy.YearlyPricePerSeat(1000, "ecole")));
            Assert.Equal((5100m, 4080m, 3060m), (LicensePolicy.YearlyPricePerSeat(20, "prepa"), LicensePolicy.YearlyPricePerSeat(200, "prepa"), LicensePolicy.YearlyPricePerSeat(1000, "prepa")));
            Assert.Equal((4200m, 3360m, 2520m), (LicensePolicy.YearlyPricePerSeat(20, "tutorat"), LicensePolicy.YearlyPricePerSeat(200, "tutorat"), LicensePolicy.YearlyPricePerSeat(1000, "tutorat")));
            Assert.Equal(6000m, LicensePolicy.YearlyPricePerSeat(20, null));
        }

        [Fact]
        public async Task Groupe_de_tutorat_devis_des_5_places_et_essai_de_10()
        {
            using var db = Db();
            Subscriptions97bTestGrid.Seed(db);
            var inst = db.Institutions.Single(i => i.Id == InstitutionId);
            inst.Mode = "tutorat";
            db.SaveChanges();
            var (svc, _, _) = Services(db);
            await Assert.ThrowsAsync<LicenseException>(() => svc.QuoteAsync(InstUser, InstitutionId, 4, null, null));
            var q = await svc.QuoteAsync(InstUser, InstitutionId, 5, null, null);
            Assert.Equal(5, q.StudentSeats);
            Assert.Equal(LicensePolicy.PricePerSeatFor(q.Term, 4200m), q.PricePerSeatTtc);
            db.PromoCodes.Add(new PromoCode
            {
                Code = "ESSAITUTO", Kind = PromotionKinds.TrialDays, TrialDays = 30, RequiresCode = false, AppliesTo = "institution_license",
                DiscountType = "Percentage", ValidFrom = DateTime.UtcNow.AddDays(-1), IsActive = true, CreatedBy = Admin, PerUserLimit = 5,
            });
            db.SaveChanges();
            Assert.Equal(10, (await svc.StartTrialAsync(InstUser, InstitutionId, null)).StudentSeats);
        }

        // 03/12/2026 : prix, réductions, minimum et essai réglables par l'admin (réglages « license.* »).
        [Fact]
        public void Reglages_admin_absents_valeurs_par_defaut_sinon_valeurs_choisies()
        {
            Assert.Equal(LicensePricing.Default, LicensePricing.From(Backend.Services.PlatformSettings.FromValues(new Dictionary<string, string>())));
            var p = LicensePricing.From(Backend.Services.PlatformSettings.FromValues(new Dictionary<string, string>
            {
                [Backend.Services.PlatformSettingDefinitions.LicensePriceSchool] = "7000",
                [Backend.Services.PlatformSettingDefinitions.LicenseTutoringPercent] = "50",
                [Backend.Services.PlatformSettingDefinitions.LicenseMinSeatsTutoring] = "3",
            }));
            Assert.Equal(7000m, LicensePolicy.YearlyPricePerSeat(20, "ecole", p));
            Assert.Equal(3500m, LicensePolicy.YearlyPricePerSeat(20, "tutorat", p));
            Assert.Equal(5950m, LicensePolicy.YearlyPricePerSeat(20, "prepa", p));
            Assert.Equal(4800m, LicensePolicy.YearlyPricePerSeat(200, "ecole", p));
            Assert.Equal(3, LicensePolicy.MinStudentSeatsFor("tutorat", p));
        }

        [Fact]
        public async Task Devis_au_prix_regle_par_l_admin()
        {
            using var db = Db();
            Subscriptions97bTestGrid.Seed(db);
            var settings = Backend.Services.PlatformSettings.FromValues(new Dictionary<string, string>
            {
                [Backend.Services.PlatformSettingDefinitions.LicensePriceSchool] = "5000",
                [Backend.Services.PlatformSettingDefinitions.LicenseMinSeatsSchool] = "15",
            });
            var svc = new InstitutionLicenseService(db, new WalletService(db, NullLogger<WalletService>.Instance), new PromotionService(db),
                new EntitlementService(db, new MemoryCache(new MemoryCacheOptions())), settings);
            var q = await svc.QuoteAsync(InstUser, InstitutionId, 15, null, null);
            Assert.Equal(5000m, q.PricePerSeatTtc);
            await Assert.ThrowsAsync<LicenseException>(() => svc.QuoteAsync(InstUser, InstitutionId, 14, null, null));
        }

        [Fact]
        public async Task Ecole_refuse_un_devis_sous_20_places()
        {
            using var db = Db();
            var (svc, _, _) = Services(db);
            await Assert.ThrowsAsync<LicenseException>(() => svc.QuoteAsync(InstUser, InstitutionId, 10, null, null));
        }

        [Fact]
        public async Task Trial_ByPromotion_OncePerInstitution()
        {
            using var db = Db();
            Subscriptions97bTestGrid.Seed(db);
            var (svc, _, ent) = Services(db);
            db.PromoCodes.Add(new PromoCode
            {
                Code = "ESSAIECOLE", Kind = PromotionKinds.TrialDays, TrialDays = 30, RequiresCode = false, AppliesTo = "institution_license",
                DiscountType = "Percentage", ValidFrom = DateTime.UtcNow.AddDays(-1), IsActive = true, CreatedBy = Admin, PerUserLimit = 5,
            });
            db.SaveChanges();
            var l = await svc.StartTrialAsync(InstUser, InstitutionId, null);
            Assert.Equal(LicenseStatuses.Trialing, l.Status);
            Assert.Equal(30, l.StudentSeats);
            Assert.True((await ent.ComputeAsync(Student)).Has(EntitlementCatalog.CatalogAccess));
            await Assert.ThrowsAsync<LicenseException>(() => svc.StartTrialAsync(InstUser, InstitutionId, null));

            // Fin de l'essai : licence terminée, droits retirés.
            await svc.RenewDueAsync(DateTime.UtcNow.AddDays(31));
            ent.Invalidate();
            Assert.False((await ent.ComputeAsync(Student)).Has(EntitlementCatalog.CatalogAccess));
        }

        [Fact]
        public async Task Renewal_FromWallet_ThenGrace_ThenExpiry()
        {
            using var db = Db();
            Subscriptions97bTestGrid.Seed(db);
            var (svc, wallet, _) = Services(db);
            await Credit(wallet, 120_000);
            var l = await svc.PurchaseAsync(InstUser, InstitutionId, 20, "quarter", null, true);
            Assert.Equal(20 * Math.Round(6000m * 3 / 11), l.TotalPriceTtc);

            var end = l.EndDate;
            await Credit(wallet, l.TotalPriceTtc);
            var r1 = await svc.RenewDueAsync(end.AddMinutes(1));
            Assert.Equal(1, r1.Renewed);
            db.ChangeTracker.Clear();
            var renewed = db.InstitutionLicenses.Single(x => x.Id == l.Id);
            Assert.Equal(end.AddMonths(3), renewed.EndDate);

            // Solde vide à l'échéance suivante : grâce de 3 jours, puis expiration.
            var balance = await wallet.GetAvailableAsync(InstUser);
            if (balance > 0) await wallet.PostAsync(new WalletEntry(InstUser, WalletEntryTypes.AdminCredit, -balance, $"drain:{Guid.NewGuid():N}", "Vidage", OwnerType: WalletOwnerTypes.Institution));
            var r2 = await svc.RenewDueAsync(renewed.EndDate.AddMinutes(1));
            Assert.Equal(1, r2.InGrace);
            db.ChangeTracker.Clear();
            var pastDue = db.InstitutionLicenses.Single(x => x.Id == l.Id);
            Assert.Equal(LicenseStatuses.PastDue, pastDue.Status);
            var r3 = await svc.RenewDueAsync(pastDue.GraceUntil!.Value.AddMinutes(1));
            Assert.Equal(1, r3.Expired);
        }
    }
}
