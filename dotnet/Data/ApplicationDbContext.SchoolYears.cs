using Microsoft.EntityFrameworkCore;
using Backend.Models.Entities;

namespace Backend.Data;

/// <summary>Années scolaires des établissements (lot 4 étape 15a). Schéma posé par Migrations/SQL_SchoolYears.sql.</summary>
public partial class ApplicationDbContext
{
    public DbSet<SchoolYear> SchoolYears => Set<SchoolYear>();

    private void OnModelCreatingSchoolYears(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SchoolYear>(entity =>
        {
            entity.ToTable("SchoolYears");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.StartsOn).HasColumnType("date");
            entity.Property(e => e.EndsOn).HasColumnType("date");
            entity.HasIndex(e => new { e.InstitutionId, e.Label });
        });
        modelBuilder.Entity<SchoolYear>().HasPublicId();
    }
}
