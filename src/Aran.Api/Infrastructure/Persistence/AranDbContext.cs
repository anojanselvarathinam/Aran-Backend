using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

public class AranDbContext : DbContext
{
    public AranDbContext(DbContextOptions<AranDbContext> options)
        : this((DbContextOptions)options)
    {
    }

    protected AranDbContext(DbContextOptions options)
        : base(options)
    {
    }

    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        var booking = modelBuilder.Entity<Booking>();
        if (Database.IsNpgsql())
        {
            booking.Property(entity => entity.RequestedAt)
                .HasConversion(value => value.ToUniversalTime(), value => value);
            booking.Property(entity => entity.RequestedAtOffsetMinutes);

            var category = modelBuilder.Entity<ServiceCategory>();
            category.ToTable("service_categories", "nearfix");
            category.Property(entity => entity.Id).HasColumnName("category_id");
        }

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
        if (Database.IsNpgsql())
        {
            actorMapping.Property(entity => entity.Issuer)
                .HasMaxLength(BookingActorMapping.MaxIdentityLength)
                .UseCollation("C");
            actorMapping.Property(entity => entity.Subject)
                .HasMaxLength(BookingActorMapping.MaxIdentityLength)
                .UseCollation("C");
            actorMapping.HasIndex(entity => new { entity.Issuer, entity.Subject }).IsUnique();

            // A valid 400 UTF-16 code-unit identity needs at most 1,200 UTF-8 bytes.
            // Bound the key size even when mappings are populated outside the API.
            actorMapping.ToTable(table =>
            {
                table.HasCheckConstraint("CK_BookingActorMapping_IssuerBytes", "octet_length(\"Issuer\") <= 1200");
                table.HasCheckConstraint("CK_BookingActorMapping_SubjectBytes", "octet_length(\"Subject\") <= 1200");
            });
            return;
        }

        // Legacy SQL Server model used by the LocalDB fixtures.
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