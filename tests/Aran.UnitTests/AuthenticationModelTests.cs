using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Aran.UnitTests;

public sealed class AuthenticationModelTests
{
    [Fact]
    public void AuthenticationModelMatchesTheCurrentMigrationSnapshot()
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql()
            .Options);

        Assert.False(db.Database.HasPendingModelChanges());

        var model = db.GetService<IDesignTimeModel>().Model;
        foreach (var entityType in new[]
                 {
                     typeof(User), typeof(Role), typeof(UserRole), typeof(UserCredential),
                     typeof(UserProfile), typeof(EmailOtpChallenge)
                 })
        {
            var entity = Assert.IsAssignableFrom<IEntityType>(model.FindEntityType(entityType));
            Assert.Equal("public", entity.GetSchema());
        }

        var roles = model.FindEntityType(typeof(Role))!;
        Assert.Contains(roles.GetIndexes(), index =>
            index.IsUnique && index.GetDatabaseName() == "roles_role_code_key");

        var users = model.FindEntityType(typeof(User))!;
        Assert.Contains(users.GetIndexes(), index =>
            index.IsUnique && index.GetDatabaseName() == "users_normalized_login_identifier_key");

        var userRoles = model.FindEntityType(typeof(UserRole))!;
        Assert.Contains(userRoles.GetIndexes(), index =>
            index.GetDatabaseName() == "IX_user_roles_role_id"
            && index.Properties.Select(property => property.Name).SequenceEqual([nameof(UserRole.RoleId)]));

        var otp = model.FindEntityType(typeof(EmailOtpChallenge))!;
        Assert.Equal(5, otp.GetCheckConstraints().Count());
    }

    [Fact]
    public void AuthenticationMigrationBoundaryContainsOnlyTheReviewedLocalMigrations()
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql()
            .Options);

        var migrationIds = db.GetService<IMigrationsAssembly>().Migrations.Keys;
        Assert.Contains("20261126091113_AddAuthenticationBaseline", migrationIds);
        Assert.Contains("20261126093325_AddUserRolesRoleIdIndex", migrationIds);
        Assert.Contains("20261126095357_AddEmailOtpChallenges", migrationIds);
        Assert.Contains("20261126163906_SecureEmailOtpChallenges", migrationIds);
        Assert.DoesNotContain("20261127233441_AddCommonBackendWithSecurity", migrationIds);
        Assert.Contains(
            "Aran.Api.Infrastructure.Persistence.Migrations.AuthenticationReconciliation.sql",
            typeof(AranDbContext).Assembly.GetManifestResourceNames());
    }
}
