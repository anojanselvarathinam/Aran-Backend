using System.Data;
using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Aran.UnitTests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AranDbContextFactoryConfigurationCollection
{
    public const string Name = "AranDbContextFactory configuration";
}

[Collection(AranDbContextFactoryConfigurationCollection.Name)]
public sealed class AranDbContextFactoryTests
{
    private const string ConnectionStringVariable = "ConnectionStrings__DefaultConnection";
    private const string SyntheticConnectionString =
        "Host=synthetic.invalid;Database=design_time_test;Username=synthetic;Password=not-a-real-secret";

    [Fact]
    public void ExplicitApprovalLoadsSyntheticDefaultConnectionFromEnvironmentWithoutConnecting()
    {
        WithProcessEnvironment(
            new Dictionary<string, string?>
            {
                [ConnectionStringVariable] = SyntheticConnectionString,
                [AranDbContextFactory.DatabaseConnectionApprovalVariable] = "YES"
            },
            () =>
            {
                using var db = new AranDbContextFactory().CreateDbContext([]);

                Assert.Equal(SyntheticConnectionString, db.Database.GetConnectionString());
                Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
            });
    }

    [Fact]
    public void DatabaseConnectionIsBlockedByDefaultEvenWhenAConnectionStringExists()
    {
        WithProcessEnvironment(
            new Dictionary<string, string?>
            {
                [ConnectionStringVariable] = SyntheticConnectionString,
                [AranDbContextFactory.DatabaseConnectionApprovalVariable] = null
            },
            () =>
            {
                using var db = new AranDbContextFactory().CreateDbContext([]);

                Assert.True(string.IsNullOrEmpty(db.Database.GetConnectionString()));
                Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);

                var exception = Assert.Throws<InvalidOperationException>(db.Database.OpenConnection);

                Assert.Contains(
                    AranDbContextFactory.DatabaseConnectionApprovalVariable,
                    exception.Message,
                    StringComparison.Ordinal);
                Assert.DoesNotContain(SyntheticConnectionString, exception.Message, StringComparison.Ordinal);
            });
    }

    [Fact]
    public void ExplicitApprovalWithMissingConfigurationFailsWithoutRevealingAConnectionString()
    {
        WithProcessEnvironment(
            new Dictionary<string, string?>
            {
                [ConnectionStringVariable] = null,
                [AranDbContextFactory.DatabaseConnectionApprovalVariable] = "YES"
            },
            () =>
            {
                var exception = Assert.Throws<InvalidOperationException>(
                    () => new AranDbContextFactory().CreateDbContext(["--ConnectionStrings:DefaultConnection="]));

                Assert.Contains("ConnectionStrings:DefaultConnection", exception.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("Password", exception.Message, StringComparison.OrdinalIgnoreCase);
            });
    }

    private static void WithProcessEnvironment(
        IReadOnlyDictionary<string, string?> overrides,
        Action action)
    {
        var previous = overrides.Keys.ToDictionary(
            key => key,
            Environment.GetEnvironmentVariable,
            StringComparer.Ordinal);

        try
        {
            foreach (var pair in overrides)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);

            action();
        }
        finally
        {
            foreach (var pair in previous)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }
}
