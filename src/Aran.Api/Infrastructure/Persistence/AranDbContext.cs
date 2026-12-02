
using Aran.Api.Infrastructure.Persistence.Configurations;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Microsoft.EntityFrameworkCore;

namespace Aran.Api.Infrastructure.Persistence;

public class AranDbContext : DbContext
{
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<GuestAccount> GuestAccounts => Set<GuestAccount>();
    public DbSet<GuestSession> GuestSessions => Set<GuestSession>();
    public DbSet<GuestRequestUsage> GuestRequestUsage => Set<GuestRequestUsage>();
    public DbSet<GuestLocation> GuestLocations => Set<GuestLocation>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<RoleApplication> RoleApplications => Set<RoleApplication>();
    public DbSet<ProviderIdentityCase> ProviderIdentityCases => Set<ProviderIdentityCase>();
    // NearFix Entities
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<ProviderCategory> ProviderCategories => Set<ProviderCategory>();
    public DbSet<ServiceCatalogEntry> Services => Set<ServiceCatalogEntry>();
    public DbSet<ServiceLabourChargeVersion> ServiceLabourChargeVersions => Set<ServiceLabourChargeVersion>();
    public DbSet<ProviderServiceRegistration> ProviderServices => Set<ProviderServiceRegistration>();
    public DbSet<ProviderInactivityReminder> ProviderInactivityReminders => Set<ProviderInactivityReminder>();
    public DbSet<ProviderReminderAttempt> ProviderReminderAttempts => Set<ProviderReminderAttempt>();
    public DbSet<ProviderReactivationRequest> ProviderReactivationRequests => Set<ProviderReactivationRequest>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingMessage> BookingMessages => Set<BookingMessage>();
    public DbSet<BookingStatusHistory> BookingStatusHistory => Set<BookingStatusHistory>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobStatusHistory> JobStatusHistory => Set<JobStatusHistory>();
    public DbSet<ArrivalReport> ArrivalReports => Set<ArrivalReport>();
    public DbSet<CompletionReview> CompletionReviews => Set<CompletionReview>();
    public DbSet<JobIssue> JobIssues => Set<JobIssue>();
    public DbSet<JobResolution> JobResolutions => Set<JobResolution>();
    public DbSet<StartWorkRequest> StartWorkRequests => Set<StartWorkRequest>();
    public DbSet<StartWorkRequestHistory> StartWorkRequestHistory => Set<StartWorkRequestHistory>();
    public DbSet<TransportSetting> TransportSettings => Set<TransportSetting>();
    public DbSet<JobFinancialAmount> JobFinancialAmounts => Set<JobFinancialAmount>();
    public DbSet<CommissionRateVersion> CommissionRateVersions => Set<CommissionRateVersion>();
    public DbSet<JobPayment> JobPayments => Set<JobPayment>();
    public DbSet<CommissionAllocation> CommissionAllocations => Set<CommissionAllocation>();
    public DbSet<JobRating> JobRatings => Set<JobRating>();
    public DbSet<JobRatingModeration> JobRatingModeration => Set<JobRatingModeration>();
    public DbSet<NearFixComplaint> NearFixComplaints => Set<NearFixComplaint>();
    public DbSet<NearFixComplaintHistory> NearFixComplaintHistory => Set<NearFixComplaintHistory>();

    // Authentication Entities
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserCredential> UserCredentials => Set<UserCredential>();
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<EmailOtpChallenge> EmailOtpChallenges => Set<EmailOtpChallenge>();
    public DbSet<RegistrationOtpChallenge> RegistrationOtpChallenges => Set<RegistrationOtpChallenge>();
    public DbSet<AdminSession> AdminSessions => Set<AdminSession>();
    public DbSet<PasswordRecoveryChallenge> PasswordRecoveryChallenges => Set<PasswordRecoveryChallenge>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<MobileSession> MobileSessions => Set<MobileSession>();
    public DbSet<MobileRefreshToken> MobileRefreshTokens => Set<MobileRefreshToken>();
    public DbSet<AdminSessionRefreshToken> AdminSessionRefreshTokens => Set<AdminSessionRefreshToken>();

    public AranDbContext(DbContextOptions<AranDbContext> options)
        : base(options)
    {
    }

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectAuditHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ProtectAuditHistory();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ProtectAuditHistory()
    {
        foreach (var entry in ChangeTracker.Entries<NearFixComplaintHistory>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Complaint history cannot be modified or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<NearFixComplaint>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Deleted || entry.State is EntityState.Modified
                && entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not
                    (nameof(NearFixComplaint.Status) or nameof(NearFixComplaint.FinalResponse)
                    or nameof(NearFixComplaint.UpdatedAtUtc))))
                throw new InvalidOperationException("Original complaint content cannot be changed or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<JobRatingModeration>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Rating moderation history cannot be modified or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<JobRating>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Deleted || entry.State is EntityState.Modified
                && entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not
                    (nameof(JobRating.PublishedAtUtc) or nameof(JobRating.ModerationStatus)
                    or nameof(JobRating.ReportedAtUtc) or nameof(JobRating.ReportedByUserId)
                    or nameof(JobRating.ReportReason))))
                throw new InvalidOperationException("Submitted ratings cannot be changed or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<JobStatusHistory>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Existing job history cannot be modified or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<JobResolution>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Existing job resolutions cannot be modified or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<JobIssue>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Existing job issues cannot be modified or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<StartWorkRequestHistory>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Existing start request history cannot be modified or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<CommissionRateVersion>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Commission rate history cannot be modified or deleted.");
        }
        foreach (var entry in ChangeTracker.Entries<CommissionAllocation>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Commission allocations cannot be modified or deleted.");
        }
        // Tracked EF operations only. Raw SQL, bulk operations and database privileges
        // require separate database-level enforcement after migration reconciliation.
        foreach (var entry in ChangeTracker.Entries<AuditLog>())
        {
            // Check audit entries even when the caller disabled automatic change detection.
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Existing audit records cannot be modified or deleted.");
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        MobileAuthenticationConfiguration.Configure(modelBuilder);
        GuestConfiguration.Configure(modelBuilder);
        modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationConfiguration());
        modelBuilder.ApplyConfiguration(new RoleApplicationConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderIdentityCaseConfiguration());

        // NearFix category collation
        modelBuilder.HasCollation(
            "nearfix",
            ServiceCategoryConfiguration.NameCollation,
            locale: "und-u-ks-level2",
            provider: "icu",
            deterministic: false);

        // NearFix configurations
        modelBuilder.ApplyConfiguration(new ServiceCategoryConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderCategoryConfiguration());
        modelBuilder.ApplyConfiguration(new ServiceCatalogConfiguration());
        modelBuilder.ApplyConfiguration(new ServiceLabourChargeVersionConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderServiceRegistrationConfiguration());
        modelBuilder.ApplyConfiguration(new BookingConfiguration());
        modelBuilder.ApplyConfiguration(new BookingMessageConfiguration());
        modelBuilder.ApplyConfiguration(new BookingStatusHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new JobConfiguration());
        modelBuilder.ApplyConfiguration(new JobStatusHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new ArrivalReportConfiguration());
        modelBuilder.ApplyConfiguration(new CompletionReviewConfiguration());
        modelBuilder.ApplyConfiguration(new JobIssueConfiguration());
        modelBuilder.ApplyConfiguration(new JobResolutionConfiguration());
        modelBuilder.ApplyConfiguration(new StartWorkRequestConfiguration());
        modelBuilder.ApplyConfiguration(new StartWorkRequestHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new TransportSettingConfiguration());
        modelBuilder.ApplyConfiguration(new JobFinancialAmountConfiguration());
        modelBuilder.ApplyConfiguration(new CommissionRateVersionConfiguration());
        modelBuilder.ApplyConfiguration(new JobPaymentConfiguration());
        modelBuilder.ApplyConfiguration(new CommissionAllocationConfiguration());
        modelBuilder.ApplyConfiguration(new JobRatingConfiguration());
        modelBuilder.ApplyConfiguration(new JobRatingModerationConfiguration());
        modelBuilder.ApplyConfiguration(new NearFixComplaintConfiguration());
        modelBuilder.ApplyConfiguration(new NearFixComplaintHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderInactivityReminderConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderReminderAttemptConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderReactivationRequestConfiguration());

        // Authentication configurations
        modelBuilder.ApplyConfiguration(new UserConfiguration());
        modelBuilder.ApplyConfiguration(new RoleConfiguration());
        modelBuilder.ApplyConfiguration(new UserRoleConfiguration());
        modelBuilder.ApplyConfiguration(new UserCredentialConfiguration());
        modelBuilder.ApplyConfiguration(new UserProfileConfiguration());
        modelBuilder.ApplyConfiguration(new EmailOtpChallengeConfiguration());
        modelBuilder.ApplyConfiguration(new RegistrationOtpChallengeConfiguration());
        modelBuilder.ApplyConfiguration(new AdminSessionConfiguration());
        modelBuilder.ApplyConfiguration(new AdminSessionRefreshTokenConfiguration());
    }
}
