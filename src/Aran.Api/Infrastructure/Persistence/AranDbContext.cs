using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.Shelters;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

public class AranDbContext(DbContextOptions<AranDbContext> options) : DbContext(options)
{
    public DbSet<DisasterInformation> Disasters => Set<DisasterInformation>();
    public DbSet<DisasterPreparednessGuidance> PreparednessGuidance => Set<DisasterPreparednessGuidance>();
    public DbSet<Shelter> Shelters => Set<Shelter>();
    public DbSet<EvacuationGuidance> EvacuationGuidance => Set<EvacuationGuidance>();
    public DbSet<ReliefRequest> ReliefRequests => Set<ReliefRequest>();
    public DbSet<ReliefRequestItem> ReliefRequestItems => Set<ReliefRequestItem>();
    public DbSet<ReliefRequestStatusHistory> ReliefRequestStatusHistory => Set<ReliefRequestStatusHistory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DisasterInformation>().HasIndex(x => new { x.PublicationStatus, x.VerificationStatus, x.ExpiresAt });
        modelBuilder.Entity<DisasterPreparednessGuidance>().HasOne(x => x.DisasterInformation).WithMany(x => x.PreparednessGuidance).HasForeignKey(x => x.DisasterInformationId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<Shelter>().ToTable(t => t.HasCheckConstraint("CK_Shelter_Capacity", "\"AvailablePlaces\" <= \"Capacity\""));
        modelBuilder.Entity<Shelter>().HasOne(x => x.EvacuationGuidance).WithOne(x => x.Shelter).HasForeignKey<EvacuationGuidance>(x => x.ShelterId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ReliefRequest>().HasIndex(x => new { x.OwnerId, x.CreatedAt });
        modelBuilder.Entity<ReliefRequest>().HasIndex(x => new { x.Status, x.Urgency, x.CreatedAt });
        modelBuilder.Entity<ReliefRequestItem>().Property(x => x.Quantity).HasPrecision(12, 2);
        base.OnModelCreating(modelBuilder);
    }
}
