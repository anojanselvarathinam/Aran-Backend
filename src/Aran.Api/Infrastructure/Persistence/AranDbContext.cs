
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
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<RoleApplication> RoleApplications => Set<RoleApplication>();
    // NearFix Entities
    public DbSet<ServiceCategory> ServiceCategories => Set<ServiceCategory>();
    public DbSet<Provider> Providers => Set<Provider>();
    public DbSet<ProviderCategory> ProviderCategories => Set<ProviderCategory>();
    public DbSet<ServiceCatalogEntry> Services => Set<ServiceCatalogEntry>();
    public DbSet<ProviderServiceRegistration> ProviderServices => Set<ProviderServiceRegistration>();
    public DbSet<ProviderInactivityReminder> ProviderInactivityReminders => Set<ProviderInactivityReminder>();
    public DbSet<ProviderReminderAttempt> ProviderReminderAttempts => Set<ProviderReminderAttempt>();
    public DbSet<ProviderReactivationRequest> ProviderReactivationRequests => Set<ProviderReactivationRequest>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<BookingMessage> BookingMessages => Set<BookingMessage>();
    public DbSet<BookingStatusHistory> BookingStatusHistory => Set<BookingStatusHistory>();

    // Authentication Entities
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<UserCredential> UserCredentials => Set<UserCredential>();
    public DbSet<UserProfile> UserProfiles => Set<UserProfile>();
    public DbSet<EmailOtpChallenge> EmailOtpChallenges => Set<EmailOtpChallenge>();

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
        modelBuilder.ApplyConfiguration(new AuditLogConfiguration());
        modelBuilder.ApplyConfiguration(new NotificationConfiguration());
        modelBuilder.ApplyConfiguration(new RoleApplicationConfiguration());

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
        modelBuilder.ApplyConfiguration(new ProviderServiceRegistrationConfiguration());
        modelBuilder.ApplyConfiguration(new BookingConfiguration());
        modelBuilder.ApplyConfiguration(new BookingMessageConfiguration());
        modelBuilder.ApplyConfiguration(new BookingStatusHistoryConfiguration());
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
    }
}
