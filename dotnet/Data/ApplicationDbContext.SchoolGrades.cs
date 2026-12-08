using Microsoft.EntityFrameworkCore;
using Backend.Models.Entities;

namespace Backend.Data;

/// <summary>Notes du mode École (lot 4 étape 13a). Schéma posé par Migrations/SQL_SchoolGrades.sql.</summary>
public partial class ApplicationDbContext
{
    public DbSet<GradingPeriod> GradingPeriods => Set<GradingPeriod>();
    public DbSet<SubjectCoefficient> SubjectCoefficients => Set<SubjectCoefficient>();
    public DbSet<SequenceGrade> SequenceGrades => Set<SequenceGrade>();
    public DbSet<SchoolReportPublication> SchoolReportPublications => Set<SchoolReportPublication>();
    public DbSet<ClassTeacherRole> ClassTeacherRoles => Set<ClassTeacherRole>();

    private void OnModelCreatingSchoolGrades(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<GradingPeriod>(entity =>
        {
            entity.ToTable("GradingPeriods");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.StartsOn).HasColumnType("date");
            entity.Property(e => e.EndsOn).HasColumnType("date");
            entity.HasIndex(e => new { e.InstitutionId, e.SchoolYear });
            entity.HasIndex(e => e.StudyGroupId);
            entity.HasOne(e => e.StudyGroup).WithMany().HasForeignKey(e => e.StudyGroupId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.ParentPeriod).WithMany().HasForeignKey(e => e.ParentPeriodId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<GradingPeriod>().HasPublicId();

        modelBuilder.Entity<SubjectCoefficient>(entity =>
        {
            entity.ToTable("SubjectCoefficients");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Coefficient).HasColumnType("numeric(4,1)");
            entity.HasIndex(e => new { e.StudyGroupId, e.Subject }).IsUnique();
            entity.HasIndex(e => e.InstitutionId);
            entity.HasOne(e => e.StudyGroup).WithMany().HasForeignKey(e => e.StudyGroupId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SubjectCoefficient>().HasPublicId();

        modelBuilder.Entity<SequenceGrade>(entity =>
        {
            entity.ToTable("SequenceGrades");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Score).HasColumnType("numeric(5,2)");
            entity.HasIndex(e => new { e.GradingPeriodId, e.StudentId, e.Subject }).IsUnique();
            entity.HasIndex(e => e.StudentId);
            entity.HasOne(e => e.GradingPeriod).WithMany().HasForeignKey(e => e.GradingPeriodId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SequenceGrade>().HasPublicId();

        modelBuilder.Entity<SchoolReportPublication>(entity =>
        {
            entity.ToTable("SchoolReportPublications");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.StudyGroupId, e.SchoolYear });
        });

        modelBuilder.Entity<ClassTeacherRole>(entity =>
        {
            entity.ToTable("ClassTeacherRoles");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.StudyGroupId);
            entity.HasIndex(e => e.TeacherId);
        });
    }
}
