using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Aran.UnitTests;

public sealed class PostgreSqlBookingMappingTests
{
    [Fact]
    public void ActiveCategoryQuery_UsesTeamSchemaAndCategoryId()
    {
        using var context = new AranDbContextFactory().CreateDbContext([]);
        var sql = ServiceCategoryQueries.Active(context)
            .Select(category => new { category.Id, category.Name })
            .ToQueryString();

        Assert.Contains("FROM nearfix.service_categories", sql);
        Assert.Contains(".category_id", sql);
        Assert.Contains(".is_active", sql);
    }

    [Fact]
    public void Model_StoresUtcAndPreservesRequestedOffsetForSummary()
    {
        using var context = new AranDbContextFactory().CreateDbContext([]);
        var entity = context.Model.FindEntityType(typeof(Booking))!;
        var requestedAt = entity.FindProperty(nameof(Booking.RequestedAt))!;
        Assert.Equal("timestamp with time zone", requestedAt.GetColumnType());
        Assert.Equal("uuid", entity.FindProperty(nameof(Booking.Id))!.GetColumnType());

        var original = new DateTimeOffset(2030, 1, 2, 12, 30, 0, TimeSpan.FromMinutes(330));
        var stored = Assert.IsType<DateTimeOffset>(requestedAt.GetValueConverter()!.ConvertToProvider(original));
        Assert.Equal(TimeSpan.Zero, stored.Offset);
        var booking = new Booking { RequestedAt = stored, RequestedAtOffsetMinutes = 330, CustomerId = Guid.NewGuid() };
        var summary = BookingProgressService.Read(booking, new BookingActor(booking.CustomerId, BookingActorRole.Customer));

        Assert.True(original.EqualsExact(summary.RequestedAt));
        Assert.True(entity.FindProperty(nameof(Booking.Status))!.IsConcurrencyToken);
        Assert.True(entity.FindProperty(nameof(Booking.SelectedPaymentMethod))!.IsConcurrencyToken);
        Assert.True(entity.FindProperty(nameof(Booking.WorkConfirmedAtUtc))!.IsConcurrencyToken);
        Assert.True(entity.FindProperty(nameof(Booking.CashAcknowledgedAtUtc))!.IsConcurrencyToken);
    }

    [Fact]
    public void Model_EnforcesExactActorIdentityAndUniqueReview()
    {
        using var context = new AranDbContextFactory().CreateDbContext([]);
        var model = context.GetService<IDesignTimeModel>().Model;
        var mapping = model.FindEntityType(typeof(BookingActorMapping))!;
        Assert.Equal("C", mapping.FindProperty(nameof(BookingActorMapping.Issuer))!.GetCollation());
        Assert.Equal("C", mapping.FindProperty(nameof(BookingActorMapping.Subject))!.GetCollation());
        var index = Assert.Single(mapping.GetIndexes());
        Assert.True(index.IsUnique);
        Assert.Equal(new[] { "Issuer", "Subject" }, index.Properties.Select(property => property.Name));

        var ddl = context.Database.GenerateCreateScript();
        Assert.Contains("octet_length", ddl);
        Assert.Contains("IX_BookingReview_BookingId", ddl);
        Assert.DoesNotContain("DATALENGTH", ddl);
    }

    [Fact]
    public void Queries_TranslateUuidTieBreakersAndTimestampFilters()
    {
        using var context = new AranDbContextFactory().CreateDbContext([]);
        var instant = new DateTimeOffset(2030, 1, 2, 12, 30, 0, TimeSpan.FromMinutes(330));
        var utc = instant.ToUniversalTime();
        var id = Guid.NewGuid();
        var historySql = context.Bookings.Where(booking =>
                booking.CreatedAtUtc >= utc &&
                (booking.RequestedAt < instant ||
                    (booking.RequestedAt <= instant && booking.Id.CompareTo(id) > 0)))
            .OrderByDescending(booking => booking.RequestedAt).ThenBy(booking => booking.Id)
            .Take(21).ToQueryString();
        var messagesSql = context.Set<BookingChatMessage>().Where(message =>
                message.BookingId == id && (message.CreatedAtUtc > utc ||
                    (message.CreatedAtUtc >= utc && message.Id.CompareTo(id) > 0)))
            .OrderBy(message => message.CreatedAtUtc).ThenBy(message => message.Id)
            .Take(21).ToQueryString();

        Assert.Contains("ORDER BY", historySql);
        Assert.Contains("LIMIT", historySql);
        Assert.Contains("ORDER BY", messagesSql);
        Assert.Contains("LIMIT", messagesSql);
    }
}
