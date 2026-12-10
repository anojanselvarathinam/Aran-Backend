using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Aran.UnitTests;

public sealed class AuthenticationModelTests
{
    [Theory]
    [InlineData("normal_user")]
    [InlineData("admin")]
    [InlineData("donor")]
    [InlineData("volunteer")]
    public async Task RescueLinkDevelopmentUserTokenCannotBypassPersistedSessionValidation(string role)
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = "merge-test",
                ["Jwt:Audience"] = "merge-test",
                ["Jwt:SigningKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            }).Build();
        var issuer = new Aran.Api.Infrastructure.Security.RescueLinkTestTokenIssuer(configuration);
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler()
            .ReadJwtToken(issuer.CreateAccessToken(Guid.NewGuid(), [role]));
        var principal = new System.Security.Claims.ClaimsPrincipal(
            new System.Security.Claims.ClaimsIdentity(token.Claims, "Bearer"));
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>().UseNpgsql().Options);
        var sessions = new Aran.Api.Services.MobileSessionService(db,
            new Aran.Api.Infrastructure.Security.JwtTokenService(configuration), TimeProvider.System);

        Assert.False(await sessions.ValidateAccessAsync(principal, default));
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Fact]
    public void AuthenticationModelMatchesTheCurrentMigrationSnapshot()
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql()
            .Options);

        GuestPendingSchemaAssertions.AssertSnapshotMatches(db);

        var model = db.GetService<IDesignTimeModel>().Model;
        foreach (var entityType in new[]
                 {
                     typeof(User), typeof(Role), typeof(UserRole), typeof(UserCredential),
                     typeof(UserProfile), typeof(EmailOtpChallenge), typeof(AdminSession), typeof(AdminSessionRefreshToken)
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
        var sessions = model.FindEntityType(typeof(AdminSession))!;
        Assert.Contains(sessions.GetIndexes(), index => index.GetDatabaseName() == "ix_admin_sessions_absolute_expires_at_utc");
        var refreshTokens = model.FindEntityType(typeof(AdminSessionRefreshToken))!;
        Assert.Contains(refreshTokens.GetIndexes(), index => index.IsUnique
            && index.GetDatabaseName() == "ux_admin_session_refresh_tokens_token_hash");
    }

    [Fact]
    public void AuthenticationMigrationsRemainOrderedBeforeTheDeployedModules()
    {
        using var db = new AranDbContext(new DbContextOptionsBuilder<AranDbContext>()
            .UseNpgsql()
            .Options);

        var migrationIds = db.GetService<IMigrationsAssembly>().Migrations.Keys
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[]
        {
            "20261121214713_InitialNearFixServiceCategories",
            "20261123041237_AddNearFixProviders",
            "20261126091113_AddAuthenticationBaseline",
            "20261126093325_AddUserRolesRoleIdIndex",
            "20261126095357_AddEmailOtpChallenges",
            "20261126163906_SecureEmailOtpChallenges",
            "20261127233441_AddCommonBackendWithSecurity",
            "20261128155037_AddNearFixProviderServices",
            "20261128175124_AddNearFixProviderServiceCoverage",
            "20261128190230_AddNearFixProviderAvailability",
            "20261128200713_AddNearFixBookings",
            "20261129231339_AddNearFixJobs",
            "20261130032354_IntegrateNearFixJobs",
            "20261130044431_CompleteNearFixJobs",
            "20261130065054_ResolveNearFixDisputes",
            "20261130110303_AddNearFixPayments",
            "20261130115329_EnableNearFixPaymentRetries",
            "20261130122300_AddNearFixRatings",
            "20261130122424_AddNearFixRatingParticipantKeys",
            "20261130125321_AddNearFixComplaints",
            "20261130175147_AddNearFixServiceLabourPricing",
            "20261201000100_EnforceMaximumTwoAdminAccounts",
            "20261201113724_AddPersistedAdminSessions",
            "20261201114749_AddAdminRefreshRotation",
            "20261201213143_AddRegistrationVerification", "20261201225249_CompleteRecoveryMobileSessionsAndProviderApplications", "20261202163506_RescueLinkDisasterRelief", "20261202164325_AddGuestAndProviderIdentityPersistence", "20261203212203_AddRescueLinkSos", "20261203213132_AddSosCommunicationStatus", "20261203214332_AddSosAuditEntityTypes", "20261203223830_AddNearFixProviderSchedule", "20261204024312_AddNearFixQuotations", "20261205093329_AddRescueLinkDonationLogisticsAndScreening", "20261205134358_AddAdminUsernameSupport", "20261207201921_AddGuestAgreement", "20261208121649_Task24_GuestReliefOwnership", "20261209060454_AddPickupCredentials", "20261210055231_AddVolunteerTasks", "20261210081536_AddIdentityFacePhoto", "20261210094158_AddUserExternalLogins", "20261210142614_NearFixBookingTimersAndCancellationRequests"
        }, migrationIds);
        Assert.Contains(
            "Aran.Api.Infrastructure.Persistence.Migrations.AuthenticationReconciliation.sql",
            typeof(AranDbContext).Assembly.GetManifestResourceNames());
    }
}
