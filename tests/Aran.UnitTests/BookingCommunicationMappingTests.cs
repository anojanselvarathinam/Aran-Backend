using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Aran.Api.Modules.NearFix.Feedback;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingCommunicationMappingTests
{
    [Theory]
    [InlineData(typeof(BookingChatMessage), false)]
    [InlineData(typeof(BookingReview), true)]
    public void SqlServerModel_MapsPrimaryKeyAndRequiredBookingForeignKey(Type entityType, bool uniqueBookingIndex)
    {
        using var context = CreateContext();
        var entity = context.Model.FindEntityType(entityType);
        Assert.NotNull(entity);

        var key = entity.FindPrimaryKey();
        Assert.NotNull(key);
        var id = Assert.Single(key.Properties);
        Assert.Equal("Id", id.Name);
        Assert.Equal(ValueGenerated.Never, id.ValueGenerated);

        var foreignKey = Assert.Single(entity.GetForeignKeys());
        Assert.Equal(typeof(Booking), foreignKey.PrincipalEntityType.ClrType);
        Assert.Equal(nameof(Booking.Id), Assert.Single(foreignKey.PrincipalKey.Properties).Name);
        var bookingId = Assert.Single(foreignKey.Properties);
        Assert.Equal("BookingId", bookingId.Name);
        Assert.False(bookingId.IsNullable);
        Assert.True(foreignKey.IsRequired);
        Assert.Equal(DeleteBehavior.NoAction, foreignKey.DeleteBehavior);

        var bookingIndex = Assert.Single(entity.GetIndexes(),
            index => index.Properties.SequenceEqual(foreignKey.Properties));
        Assert.Equal(uniqueBookingIndex, bookingIndex.IsUnique);
    }

    [Theory]
    [InlineData(typeof(BookingChatMessage), nameof(BookingChatMessage.Text), false)]
    [InlineData(typeof(BookingReview), nameof(BookingReview.Comment), true)]
    public void SqlServerModel_MapsTextAsUnicodeWithExpectedLengthAndNullability(
        Type entityType, string propertyName, bool nullable)
    {
        using var context = CreateContext();
        var property = context.Model.FindEntityType(entityType)?.FindProperty(propertyName);
        Assert.NotNull(property);
        Assert.Equal(2_000, property.GetMaxLength());
        Assert.True(property.IsUnicode());
        Assert.Equal(nullable, property.IsNullable);
        Assert.Equal("nvarchar(2000)", property.GetColumnType());
    }

    private static AranDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AranDbContext>().UseSqlServer().Options);
}
