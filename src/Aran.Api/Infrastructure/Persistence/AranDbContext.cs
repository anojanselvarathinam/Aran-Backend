using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

public class AranDbContext : DbContext
{
    public AranDbContext(DbContextOptions<AranDbContext> options)
        : base(options)
    {
    }

    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var booking = modelBuilder.Entity<Booking>();
        booking.Property(entity => entity.Status).IsConcurrencyToken();
        booking.Property(entity => entity.SelectedPaymentMethod).IsConcurrencyToken();
        booking.Property(entity => entity.WorkConfirmedAtUtc).IsConcurrencyToken();
        booking.Property(entity => entity.CashAcknowledgedAtUtc).IsConcurrencyToken();
        booking.Property(entity => entity.CompletedAtUtc);

        var message = modelBuilder.Entity<BookingChatMessage>();
        message.HasKey(entity => entity.Id);
        message.Property(entity => entity.Id).ValueGeneratedNever();
        message.HasOne<Booking>().WithMany()
            .HasForeignKey(entity => entity.BookingId)
            .IsRequired()
            .OnDelete(DeleteBehavior.NoAction);
        message.Property(entity => entity.Text)
            .IsRequired()
            .IsUnicode()
            .HasMaxLength(BookingChatService.MaxMessageLength);

        var review = modelBuilder.Entity<BookingReview>();
        review.HasKey(entity => entity.Id);
        review.Property(entity => entity.Id).ValueGeneratedNever();
        review.HasOne<Booking>().WithMany()
            .HasForeignKey(entity => entity.BookingId)
            .IsRequired()
            .OnDelete(DeleteBehavior.NoAction);
        review.HasIndex(entity => entity.BookingId).IsUnique();
        review.Property(entity => entity.Comment)
            .IsRequired(false)
            .IsUnicode()
            .HasMaxLength(BookingReviewService.MaxCommentLength);

        var actorMapping = modelBuilder.Entity<BookingActorMapping>();
        actorMapping.Property(entity => entity.Issuer)
            .HasMaxLength(BookingActorMapping.MaxIdentityLength)
            .IsUnicode()
            .UseCollation("Latin1_General_100_BIN2");
        actorMapping.Property(entity => entity.Subject)
            .HasMaxLength(BookingActorMapping.MaxIdentityLength)
            .IsUnicode()
            .UseCollation("Latin1_General_100_BIN2");

        // Byte lengths distinguish strings that SQL Server equality pads to the same value.
        actorMapping.Property<int>("IssuerByteLength")
            .HasComputedColumnSql("DATALENGTH([Issuer])", stored: true);
        actorMapping.Property<int>("SubjectByteLength")
            .HasComputedColumnSql("DATALENGTH([Subject])", stored: true);
        actorMapping.HasIndex(nameof(BookingActorMapping.Issuer), nameof(BookingActorMapping.Subject),
                "IssuerByteLength", "SubjectByteLength")
            .IsUnique()
            .IsClustered(false);
    }
}