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
        var disaster = modelBuilder.Entity<DisasterInformation>();
        disaster.Property(x => x.TitleEnglish).HasMaxLength(200).IsRequired();
        disaster.Property(x => x.TitleSinhala).HasMaxLength(200).IsRequired();
        disaster.Property(x => x.TitleTamil).HasMaxLength(200).IsRequired();
        disaster.Property(x => x.ContentEnglish).HasMaxLength(10000).IsRequired();
        disaster.Property(x => x.ContentSinhala).HasMaxLength(10000).IsRequired();
        disaster.Property(x => x.ContentTamil).HasMaxLength(10000).IsRequired();
        disaster.Property(x => x.Category).HasMaxLength(100).IsRequired();
        disaster.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        disaster.Property(x => x.VerificationStatus).HasConversion<int>();
        disaster.Property(x => x.PublicationStatus).HasConversion<int>();
        disaster.HasIndex(x => new { x.PublicationStatus, x.VerificationStatus, x.ExpiresAt });

        var preparedness = modelBuilder.Entity<DisasterPreparednessGuidance>();
        preparedness.Property(x => x.TitleEnglish).HasMaxLength(200).IsRequired();
        preparedness.Property(x => x.TitleSinhala).HasMaxLength(200).IsRequired();
        preparedness.Property(x => x.TitleTamil).HasMaxLength(200).IsRequired();
        preparedness.Property(x => x.ContentEnglish).HasMaxLength(10000).IsRequired();
        preparedness.Property(x => x.ContentSinhala).HasMaxLength(10000).IsRequired();
        preparedness.Property(x => x.ContentTamil).HasMaxLength(10000).IsRequired();
        preparedness.Property(x => x.Category).HasMaxLength(100).IsRequired();
        preparedness.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        preparedness.Property(x => x.VerificationStatus).HasConversion<int>();
        preparedness.Property(x => x.PublicationStatus).HasConversion<int>();
        preparedness.HasOne(x => x.DisasterInformation)
            .WithMany(x => x.PreparednessGuidance)
            .HasForeignKey(x => x.DisasterInformationId)
            .OnDelete(DeleteBehavior.Cascade);

        var shelter = modelBuilder.Entity<Shelter>();
        shelter.Property(x => x.Name).HasMaxLength(200).IsRequired();
        shelter.Property(x => x.Address).HasMaxLength(1000);
        shelter.Property(x => x.ContactName).HasMaxLength(100);
        shelter.Property(x => x.ContactPhone).HasMaxLength(30);
        shelter.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        shelter.Property(x => x.FacilitiesJson).HasColumnType("text");
        shelter.ToTable(t => t.HasCheckConstraint("CK_Shelter_Capacity", "\"AvailablePlaces\" <= \"Capacity\""));
        shelter.HasOne(x => x.EvacuationGuidance)
            .WithOne(x => x.Shelter)
            .HasForeignKey<EvacuationGuidance>(x => x.ShelterId)
            .OnDelete(DeleteBehavior.Cascade);

        var guidance = modelBuilder.Entity<EvacuationGuidance>();
        guidance.Property(x => x.ContentEnglish).HasMaxLength(5000).IsRequired();
        guidance.Property(x => x.ContentSinhala).HasMaxLength(5000).IsRequired();
        guidance.Property(x => x.ContentTamil).HasMaxLength(5000).IsRequired();
        guidance.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        guidance.HasIndex(x => x.ShelterId).IsUnique();

        var relief = modelBuilder.Entity<ReliefRequest>();
        relief.Property(x => x.OwnerId).HasMaxLength(200).IsRequired();
        relief.Property(x => x.LocationDescription).HasMaxLength(1000).IsRequired();
        relief.Property(x => x.AdminNotes).HasMaxLength(2000);
        relief.Property(x => x.Urgency).HasConversion<int>();
        relief.Property(x => x.Status).HasConversion<int>();
        relief.HasIndex(x => new { x.OwnerId, x.CreatedAt });
        relief.HasIndex(x => new { x.Status, x.Urgency, x.CreatedAt });
        relief.HasMany(x => x.Items).WithOne(x => x.ReliefRequest).HasForeignKey(x => x.ReliefRequestId).OnDelete(DeleteBehavior.Cascade);
        relief.HasMany(x => x.StatusHistory).WithOne(x => x.ReliefRequest).HasForeignKey(x => x.ReliefRequestId).OnDelete(DeleteBehavior.Cascade);

        var item = modelBuilder.Entity<ReliefRequestItem>();
        item.Property(x => x.Category).HasMaxLength(100).IsRequired();
        item.Property(x => x.ItemName).HasMaxLength(200).IsRequired();
        item.Property(x => x.Unit).HasMaxLength(30).IsRequired();
        item.Property(x => x.Quantity).HasPrecision(12, 2);

        var history = modelBuilder.Entity<ReliefRequestStatusHistory>();
        history.Property(x => x.ChangedBy).HasMaxLength(200).IsRequired();
        history.Property(x => x.Note).HasMaxLength(1000);
        history.Property(x => x.PreviousStatus).HasConversion<int?>();
        history.Property(x => x.NewStatus).HasConversion<int>();
        history.HasIndex(x => new { x.ReliefRequestId, x.ChangedAt });

        base.OnModelCreating(modelBuilder);
    }
}
