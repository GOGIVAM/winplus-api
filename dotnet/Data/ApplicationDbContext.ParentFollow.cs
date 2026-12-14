using Microsoft.EntityFrameworkCore;
using Backend.Models.Entities;

namespace Backend.Data;

/// <summary>Suivi détaillé par le parent : demandes de rapport au tuteur. Schéma posé par Migrations/SQL_ParentReportRequests.sql.</summary>
public partial class ApplicationDbContext
{
    public DbSet<ParentReportRequest> ParentReportRequests => Set<ParentReportRequest>();

    private void OnModelCreatingParentFollow(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ParentReportRequest>(entity =>
        {
            entity.ToTable("ParentReportRequests");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Status).HasMaxLength(20);
            entity.Property(e => e.Message).HasMaxLength(1000);
            entity.Property(e => e.DeclineReason).HasMaxLength(500);
            entity.HasIndex(e => new { e.TutorUserId, e.Status });
            entity.HasIndex(e => new { e.ParentId, e.ChildId });
            entity.HasOne(e => e.Parent).WithMany().HasForeignKey(e => e.ParentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Child).WithMany().HasForeignKey(e => e.ChildId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Tutor).WithMany().HasForeignKey(e => e.TutorUserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
