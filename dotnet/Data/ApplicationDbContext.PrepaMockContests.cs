using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Data;

/// <summary>
/// Prépa, lot 3 étape 10 : concours blancs à plusieurs épreuves.
/// Schéma posé par Migrations/SQL_PrepaMockContests.sql.
/// </summary>
public partial class ApplicationDbContext
{
    public DbSet<PrepaMockContest> PrepaMockContests => Set<PrepaMockContest>();
    public DbSet<PrepaMockContestPaper> PrepaMockContestPapers => Set<PrepaMockContestPaper>();
    public DbSet<PrepaMockContestMark> PrepaMockContestMarks => Set<PrepaMockContestMark>();

    private void OnModelCreatingPrepaMockContests(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PrepaMockContest>(entity =>
        {
            entity.ToTable("PrepaMockContests");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.InstitutionId);
            entity.Property(e => e.PassMark).HasPrecision(5, 2);
            entity.Property(e => e.EliminatoryMark).HasPrecision(5, 2);
        });
        modelBuilder.Entity<PrepaMockContest>().HasPublicId();

        modelBuilder.Entity<PrepaMockContestPaper>(entity =>
        {
            entity.ToTable("PrepaMockContestPapers");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.ContestId);
            entity.Property(e => e.Coefficient).HasPrecision(5, 2);
            entity.Property(e => e.MaxMark).HasPrecision(6, 2);
            entity.HasOne(e => e.Contest).WithMany(c => c.Papers).HasForeignKey(e => e.ContestId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PrepaMockContestMark>(entity =>
        {
            entity.ToTable("PrepaMockContestMarks");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.PaperId, e.StudentId }).IsUnique();
            entity.HasIndex(e => e.StudentId);
            entity.Property(e => e.Mark).HasPrecision(6, 2);
            entity.HasOne(e => e.Paper).WithMany(p => p.Marks).HasForeignKey(e => e.PaperId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
