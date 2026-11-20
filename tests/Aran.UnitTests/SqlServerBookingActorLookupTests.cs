using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Modules.NearFix.Bookings.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Aran.UnitTests;

public sealed class SqlServerBookingActorLookupTests
{
    [Fact]
    public void SqlServerModel_UsesBinaryCollationAndUniqueLengthSensitiveIndex()
    {
        using var context = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlServer().Options);
        var mapping = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(BookingActorMapping));
        Assert.NotNull(mapping);

        AssertIdentityProperty(mapping, nameof(BookingActorMapping.Issuer), "IssuerByteLength");
        AssertIdentityProperty(mapping, nameof(BookingActorMapping.Subject), "SubjectByteLength");

        var index = Assert.Single(mapping.GetIndexes());
        Assert.True(index.IsUnique);
        Assert.False(index.IsClustered());
        Assert.Equal(new[] { "Issuer", "Subject", "IssuerByteLength", "SubjectByteLength" },
            index.Properties.Select(property => property.Name));

        var ddl = context.Database.GenerateCreateScript();
        Assert.Contains("CREATE UNIQUE NONCLUSTERED INDEX", ddl);
        Assert.Contains("[IssuerByteLength] AS DATALENGTH([Issuer]) PERSISTED", ddl);
        Assert.Contains("[SubjectByteLength] AS DATALENGTH([Subject]) PERSISTED", ddl);
    }

    [Fact]
    public async Task Lookup_ResolvesOnlyTheExactPairAndDoesNotTrackResults()
    {
        const string issuer = "https://issuer.example";
        const string subject = "Account";
        var options = new DbContextOptionsBuilder<AranDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var customerId = Guid.NewGuid();
        var providerId = Guid.NewGuid();

        await using (var writer = new AranDbContext(options))
        {
            writer.AddRange(
                new BookingActorMapping { Issuer = issuer, Subject = subject, ParticipantId = customerId, Role = BookingActorRole.Customer },
                new BookingActorMapping { Issuer = issuer + " ", Subject = subject + " ", ParticipantId = providerId, Role = BookingActorRole.Provider });
            await writer.SaveChangesAsync();
        }

        await using var reader = new AranDbContext(options);
        var resolver = new BookingActorResolver(new SqlServerBookingActorLookup(reader));

        Assert.Equal(new BookingActor(customerId, BookingActorRole.Customer), await resolver.ResolveAsync(issuer, subject));
        Assert.Equal(new BookingActor(providerId, BookingActorRole.Provider), await resolver.ResolveAsync(issuer + " ", subject + " "));
        Assert.Null(await resolver.ResolveAsync(issuer.ToUpperInvariant(), subject));
        Assert.Null(await resolver.ResolveAsync(issuer, subject.ToLowerInvariant()));
        Assert.Null(await resolver.ResolveAsync(issuer, subject + " "));
        Assert.Null(await resolver.ResolveAsync(issuer + " ", subject));
        Assert.Empty(reader.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Lookup_RejectsOversizedValuesWithoutRequiringAConnection()
    {
        using var context = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseSqlServer().Options);
        var resolver = new BookingActorResolver(new SqlServerBookingActorLookup(context));
        var oversized = new string('x', BookingActorMapping.MaxIdentityLength + 1);

        Assert.Null(await resolver.ResolveAsync(oversized, "subject"));
        Assert.Null(await resolver.ResolveAsync("issuer", oversized));
    }

    private static void AssertIdentityProperty(IEntityType mapping, string name, string lengthName)
    {
        var property = mapping.FindProperty(name);
        Assert.NotNull(property);
        Assert.False(property.IsNullable);
        Assert.True(property.IsUnicode());
        Assert.Equal(400, property.GetMaxLength());
        Assert.Equal("nvarchar(400)", property.GetColumnType());
        Assert.Equal("Latin1_General_100_BIN2", property.GetCollation());

        var length = mapping.FindProperty(lengthName);
        Assert.NotNull(length);
        Assert.Equal($"DATALENGTH([{name}])", length.GetComputedColumnSql());
        Assert.True(length.GetIsStored());
    }
}
