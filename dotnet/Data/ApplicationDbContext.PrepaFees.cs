using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Data;

/// <summary>
/// Prépa, lot 3 étape 12 : frais de session (échéancier, tranches, paiements, sorties, rappels).
/// Schéma posé par Migrations/SQL_PrepaFees.sql.
/// </summary>
public partial class ApplicationDbContext
{
    public DbSet<PrepaFeeSchedule> PrepaFeeSchedules => Set<PrepaFeeSchedule>();
    public DbSet<PrepaFeeInstallment> PrepaFeeInstallments => Set<PrepaFeeInstallment>();
    public DbSet<PrepaFeePayment> PrepaFeePayments => Set<PrepaFeePayment>();
    public DbSet<PrepaFeePayout> PrepaFeePayouts => Set<PrepaFeePayout>();
    public DbSet<PrepaFeeReminder> PrepaFeeReminders => Set<PrepaFeeReminder>();

    private void OnModelCreatingPrepaFees(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PrepaFeeSchedule>(entity =>
        {
            entity.ToTable("PrepaFeeSchedules");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.GroupId).IsUnique();
            entity.HasIndex(e => e.InstitutionId);
        });

        modelBuilder.Entity<PrepaFeeInstallment>(entity =>
        {
            entity.ToTable("PrepaFeeInstallments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ScheduleId);
            entity.Property(e => e.AmountXaf).HasPrecision(12, 0);
            entity.HasOne(e => e.Schedule).WithMany(s => s.Installments).HasForeignKey(e => e.ScheduleId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PrepaFeePayment>(entity =>
        {
            entity.ToTable("PrepaFeePayments");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.InstitutionId);
            entity.HasIndex(e => new { e.ScheduleId, e.StudentId });
            entity.HasIndex(e => e.NotchpayReference);
            entity.Property(e => e.AmountXaf).HasPrecision(12, 0);
        });
        modelBuilder.Entity<PrepaFeePayment>().HasPublicId();

        modelBuilder.Entity<PrepaFeePayout>(entity =>
        {
            entity.ToTable("PrepaFeePayouts");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.WithdrawalId).IsUnique();
            entity.HasIndex(e => e.InstitutionId);
            entity.Property(e => e.AmountXaf).HasPrecision(12, 0);
        });

        modelBuilder.Entity<PrepaFeeReminder>(entity =>
        {
            entity.ToTable("PrepaFeeReminders");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.InstallmentId, e.StudentId, e.Kind }).IsUnique();
        });
    }
}
