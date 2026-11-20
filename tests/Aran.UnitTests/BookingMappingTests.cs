using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Aran.UnitTests;

public sealed class BookingMappingTests
{
    [Theory]
    [InlineData(nameof(Booking.SelectedPaymentMethod), typeof(PaymentMethod?))]
    [InlineData(nameof(Booking.WorkConfirmedAtUtc), typeof(DateTimeOffset?))]
    [InlineData(nameof(Booking.CashAcknowledgedAtUtc), typeof(DateTimeOffset?))]
    [InlineData(nameof(Booking.CompletedAtUtc), typeof(DateTimeOffset?))]
    public void SqlServerModel_MapsNullableMilestoneWithoutDatabaseDefault(string name, Type clrType)
    {
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlServer().Options;
        using var context = new AranDbContext(options);

        var entity = context.Model.FindEntityType(typeof(Booking));
        Assert.NotNull(entity);
        var table = StoreObjectIdentifier.Create(entity, StoreObjectType.Table);
        Assert.NotNull(table);

        var property = entity.FindProperty(name);
        Assert.NotNull(property);
        Assert.NotNull(property.PropertyInfo);
        Assert.NotNull(property.GetColumnName(table.Value));
        Assert.Equal(clrType, property.ClrType);
        Assert.True(property.IsNullable);
        Assert.Null(property.GetDefaultValue());
        Assert.Null(property.GetDefaultValueSql());
        Assert.Equal(ValueGenerated.Never, property.ValueGenerated);
    }
}
