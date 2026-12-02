using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Xunit;

namespace Aran.UnitTests;

// Require a complete current snapshot and retain the exact Guest/provider identity
// structural contract for inspection of the migration that closes the former gap.
internal static class GuestPendingSchemaAssertions
{
    internal static void AssertSnapshotMatches(AranDbContext db)
    {
        Assert.False(db.Database.HasPendingModelChanges());
        var snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model, designTime: true);
        AssertSnapshotMatches(db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel()));
    }

    internal static void AssertSnapshotMatches(IReadOnlyList<MigrationOperation> changes)
        => Assert.Empty(changes);

    internal static void AssertOnlyGuestChanges(IReadOnlyList<MigrationOperation> changes)
    {
        Assert.Equal(14, changes.Count);
        Assert.All(changes, x => Assert.True(x is CreateTableOperation or CreateIndexOperation));
        var tables = changes.OfType<CreateTableOperation>().OrderBy(x => x.Name).ToArray();
        Assert.Equal(new[] { "guest_accounts", "guest_locations", "guest_request_usage", "guest_sessions", "provider_identity_cases" }, tables.Select(x => x.Name));
        Assert.All(tables, table => { Assert.Equal("public", table.Schema); Assert.NotNull(table.PrimaryKey); });
        Assert.Equal(new[] { "ix_guest_accounts_converted_user", "ix_guest_sessions_expiry", "ix_guest_sessions_guest", "ix_provider_identity_owner", "ix_provider_identity_reviewer", "ix_provider_identity_status", "ux_guest_locations_request", "ux_guest_sessions_token_hash", "ux_guest_usage_idempotency" },
            changes.OfType<CreateIndexOperation>().Select(x => x.Name).Order());
        Assert.All(changes.OfType<CreateIndexOperation>(), x => {
            Assert.Equal("public", x.Schema);
            Assert.Equal(x.Name.StartsWith("ux_", StringComparison.Ordinal), x.IsUnique);
        });
        var account = tables.Single(x => x.Name == "guest_accounts");
        var link = Assert.Single(account.ForeignKeys);
        Assert.Equal("users", link.PrincipalTable);
        Assert.Equal(ReferentialAction.Restrict, link.OnDelete);
        Assert.True(account.Columns.Single(x => x.Name == "converted_user_id").IsNullable);
        Assert.Equal("uuid", account.Columns.Single(x => x.Name == "converted_user_id").ColumnType);
        Assert.Contains(account.CheckConstraints, x => x.Sql == "used_requests BETWEEN 0 AND 3");
        var identity = tables.Single(x => x.Name == "provider_identity_cases");
        Assert.Equal(3, identity.ForeignKeys.Count);
        Assert.Contains(identity.ForeignKeys, x => x.PrincipalTable == "role_applications" && x.Columns.SequenceEqual(new[] { "application_id" }));
        Assert.Contains(identity.ForeignKeys, x => x.PrincipalTable == "users" && x.Columns.SequenceEqual(new[] { "user_id" }));
        Assert.Contains(identity.ForeignKeys, x => x.PrincipalTable == "users" && x.Columns.SequenceEqual(new[] { "reviewed_by" }));
        Assert.All(identity.ForeignKeys, x => Assert.Equal(ReferentialAction.Restrict, x.OnDelete));
        Assert.Contains(identity.CheckConstraints, x => x.Name == "provider_identity_submission");
        foreach (var table in tables.Where(x => x.Name is not ("guest_accounts" or "provider_identity_cases")))
        {
            var owner = Assert.Single(table.ForeignKeys);
            Assert.Equal("guest_accounts", owner.PrincipalTable);
            Assert.Equal(new[] { "guest_id" }, owner.Columns);
            Assert.Equal(ReferentialAction.Cascade, owner.OnDelete);
        }
    }
}
