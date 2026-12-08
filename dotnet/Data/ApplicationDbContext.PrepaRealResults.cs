using Backend.Models.Entities;
using Microsoft.EntityFrameworkCore;

namespace Backend.Data;

/// <summary>
/// Prépa, lot 3 étape 11 : résultats réels des candidats et publication du taux de réussite.
/// Schéma posé par Migrations/SQL_PrepaRealResults.sql.
/// </summary>
public partial class ApplicationDbContext
{
    public DbSet<PrepaRealResult> PrepaRealResults => Set<PrepaRealResult>();
    public DbSet<PrepaResultSettings> PrepaResultSettings => Set<PrepaResultSettings>();

    private void OnModelCreatingPrepaRealResults(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PrepaRealResult>(entity =>
        {
            entity.ToTable("PrepaRealResults");
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => new { e.GroupId, e.StudentId }).IsUnique();
            entity.HasIndex(e => e.InstitutionId);
            entity.HasIndex(e => e.StudentId);
        });

        modelBuilder.Entity<PrepaResultSettings>(entity =>
        {
            entity.ToTable("PrepaResultSettings");
            entity.HasKey(e => e.InstitutionId);
            entity.Property(e => e.InstitutionId).ValueGeneratedNever();
        });
    }
}
