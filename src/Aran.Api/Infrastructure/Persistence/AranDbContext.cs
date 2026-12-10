using Aran.Api.Infrastructure.Persistence.Configurations;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.Quotations;
using Aran.Api.Modules.NearFix.Bookings.Models;
using Aran.Api.Modules.NearFix.ServiceCategories;
using Aran.Api.Modules.RescueLink.DisasterInformation.Models;
using Aran.Api.Modules.RescueLink.Donations;
using Aran.Api.Modules.RescueLink.Relief;
using Aran.Api.Modules.RescueLink.Shelters;
using Aran.Api.Modules.RescueLink.Sos;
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
    public DbSet<ProviderSchedule> ProviderSchedules => Set<ProviderSchedule>();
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
    public DbSet<BookingCancellationCase> BookingCancellationRequests => Set<BookingCancellationCase>();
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
    public DbSet<Quotation> Quotations => Set<Quotation>();
    public DbSet<QuotationItem> QuotationItems => Set<QuotationItem>();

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
    public DbSet<UserExternalLogin> UserExternalLogins => Set<UserExternalLogin>();

    // RescueLink Entities
    public DbSet<DisasterInformation> Disasters => Set<DisasterInformation>();
    public DbSet<DisasterPreparednessGuidance> PreparednessGuidance => Set<DisasterPreparednessGuidance>();
    public DbSet<Shelter> Shelters => Set<Shelter>();
    public DbSet<EvacuationGuidance> EvacuationGuidance => Set<EvacuationGuidance>();
    public DbSet<ReliefRequest> ReliefRequests => Set<ReliefRequest>();
    public DbSet<ReliefRequestItem> ReliefRequestItems => Set<ReliefRequestItem>();
    public DbSet<ReliefRequestStatusHistory> ReliefRequestStatusHistory => Set<ReliefRequestStatusHistory>();
    public DbSet<SosRequest> SosRequests => Set<SosRequest>();
    public DbSet<SosRequestHistory> SosRequestHistory => Set<SosRequestHistory>();
    public DbSet<SosAlertRecipient> SosAlertRecipients => Set<SosAlertRecipient>();
    public DbSet<EmergencyContact> EmergencyContacts => Set<EmergencyContact>();

    // RescueLink donations, inventory, delivery and advisory screening entities
    public DbSet<Donation> Donations => Set<Donation>();
    public DbSet<DonationItem> DonationItems => Set<DonationItem>();
    public DbSet<DonationStatusHistory> DonationStatusHistory => Set<DonationStatusHistory>();
    public DbSet<ReliefHub> ReliefHubs => Set<ReliefHub>();
    public DbSet<InventoryItem> InventoryItems => Set<InventoryItem>();
    public DbSet<InventoryReceipt> InventoryReceipts => Set<InventoryReceipt>();
    public DbSet<InventoryAllocation> InventoryAllocations => Set<InventoryAllocation>();
    public DbSet<InventoryTransfer> InventoryTransfers => Set<InventoryTransfer>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<ReliefDelivery> ReliefDeliveries => Set<ReliefDelivery>();
    public DbSet<DeliveryAssignment> DeliveryAssignments => Set<DeliveryAssignment>();
    public DbSet<DeliveryItem> DeliveryItems => Set<DeliveryItem>();
    public DbSet<DeliveryStatusHistory> DeliveryStatusHistory => Set<DeliveryStatusHistory>();
    public DbSet<DeliveryConfirmation> DeliveryConfirmations => Set<DeliveryConfirmation>();
    public DbSet<PickupCredential> PickupCredentials => Set<PickupCredential>();
    public DbSet<Aran.Api.Modules.RescueLink.Volunteers.VolunteerPresence> VolunteerPresence => Set<Aran.Api.Modules.RescueLink.Volunteers.VolunteerPresence>();
    public DbSet<RequestScreeningResult> RequestScreeningResults => Set<RequestScreeningResult>();
    public DbSet<RequestScreeningFlag> RequestScreeningFlags => Set<RequestScreeningFlag>();
    public DbSet<RequestScreeningReview> RequestScreeningReviews => Set<RequestScreeningReview>();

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
        ProtectAppendOnly<DonationStatusHistory>("Donation status history cannot be modified or deleted.");
        ProtectAppendOnly<InventoryReceipt>("Physical receipt records cannot be modified or deleted.");
        ProtectAppendOnly<InventoryTransaction>("Inventory transactions cannot be modified or deleted.");
        ProtectAppendOnly<DeliveryStatusHistory>("Delivery status history cannot be modified or deleted.");
        ProtectAppendOnly<DeliveryConfirmation>("Delivery confirmations cannot be modified or deleted.");
        ProtectAppendOnly<RequestScreeningFlag>("Screening flags cannot be modified or deleted.");
        ProtectAppendOnly<RequestScreeningReview>("Screening review history cannot be modified or deleted.");
        foreach (var entry in ChangeTracker.Entries<RequestScreeningResult>())
        {
            entry.DetectChanges();
            if (entry.State == EntityState.Deleted || entry.State == EntityState.Modified
                && entry.Properties.Any(p => p.IsModified && p.Metadata.Name is not
                    (nameof(RequestScreeningResult.ReviewStatus) or nameof(RequestScreeningResult.ReviewedAtUtc))))
                throw new InvalidOperationException("Screening analysis results cannot be changed or deleted; only review state may change.");
        }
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
        foreach (var entry in ChangeTracker.Entries<SosRequestHistory>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("SOS history cannot be modified or deleted.");
        }
    }

    private void ProtectAppendOnly<TEntity>(string message) where TEntity : class
    {
        foreach (var entry in ChangeTracker.Entries<TEntity>())
        {
            entry.DetectChanges();
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException(message);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        MobileAuthenticationConfiguration.Configure(modelBuilder);
        ExternalLoginConfiguration.Configure(modelBuilder);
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
        modelBuilder.ApplyConfiguration(new ProviderScheduleConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderCategoryConfiguration());
        modelBuilder.ApplyConfiguration(new ServiceCatalogConfiguration());
        modelBuilder.ApplyConfiguration(new ServiceLabourChargeVersionConfiguration());
        modelBuilder.ApplyConfiguration(new ProviderServiceRegistrationConfiguration());
        modelBuilder.ApplyConfiguration(new BookingConfiguration());
        modelBuilder.ApplyConfiguration(new BookingMessageConfiguration());
        modelBuilder.ApplyConfiguration(new BookingStatusHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new BookingCancellationCaseConfiguration());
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
        modelBuilder.ApplyConfiguration(new QuotationConfiguration());
        modelBuilder.ApplyConfiguration(new QuotationItemConfiguration());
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

        ConfigureRescueLink(modelBuilder);
        ConfigureSos(modelBuilder);
        ConfigureDonationLogistics(modelBuilder);
    }

    private static void ConfigureSos(ModelBuilder modelBuilder)
    {
        ConfigureSnakeCase(modelBuilder.Entity<SosRequest>());
        ConfigureSnakeCase(modelBuilder.Entity<SosRequestHistory>());
        ConfigureSnakeCase(modelBuilder.Entity<SosAlertRecipient>());
        ConfigureSnakeCase(modelBuilder.Entity<EmergencyContact>());
        var request = modelBuilder.Entity<SosRequest>();
        request.ToTable("sos_requests", "public", t =>
        {
            t.HasCheckConstraint("sos_single_owner", "(owner_user_id IS NULL) <> (owner_guest_id IS NULL)");
            t.HasCheckConstraint("sos_coordinate_pair", "(latitude IS NULL) = (longitude IS NULL)");
            t.HasCheckConstraint("sos_coordinate_range", "(latitude IS NULL OR latitude BETWEEN -90 AND 90) AND (longitude IS NULL OR longitude BETWEEN -180 AND 180)");
            t.HasCheckConstraint("sos_corrected_coordinate_pair", "(corrected_latitude IS NULL) = (corrected_longitude IS NULL)");
            t.HasCheckConstraint("sos_accuracy_range", "location_accuracy_meters IS NULL OR location_accuracy_meters BETWEEN 0 AND 100000");
            t.HasCheckConstraint("sos_review_status_valid", "review_status IN ('AwaitingReview','UnderReview','Reviewed')");
        });
        request.Property(x => x.CanonicalHash).HasMaxLength(64).IsRequired();
        request.Property(x => x.ReporterType).HasMaxLength(24).IsRequired();
        request.Property(x => x.AffectedPersonName).HasMaxLength(120);
        request.Property(x => x.ReviewStatus).HasConversion<string>().HasMaxLength(24);
        request.Property(x => x.ServerReceiptStatus).HasMaxLength(24).IsRequired();
        request.Property(x => x.PersonalSmsStatus).HasMaxLength(32).IsRequired();
        request.Property(x => x.DemonstrationReceiverStatus).HasMaxLength(32).IsRequired();
        request.Property(x => x.EmergencyCategory).HasMaxLength(80);
        request.Property(x => x.Description).HasMaxLength(2000);
        request.Property(x => x.ReporterPhone).HasMaxLength(30);
        request.Property(x => x.AffectedPersonPhone).HasMaxLength(30);
        request.Property(x => x.LocationDescription).HasMaxLength(1000);
        request.Property(x => x.NearbyLandmark).HasMaxLength(300);
        request.Property(x => x.Urgency).HasMaxLength(30);
        request.Property(x => x.LocationCorrectionReason).HasMaxLength(500);
        request.HasIndex(x => new { x.OwnerUserId, x.ClientRequestId }).IsUnique().HasFilter("owner_user_id IS NOT NULL");
        request.HasIndex(x => new { x.OwnerGuestId, x.ClientRequestId }).IsUnique().HasFilter("owner_guest_id IS NOT NULL");
        request.HasIndex(x => new { x.ReviewStatus, x.ServerReceivedAtUtc });
        request.HasOne<User>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
        request.HasOne<GuestAccount>().WithMany().HasForeignKey(x => x.OwnerGuestId).OnDelete(DeleteBehavior.Restrict);
        request.HasMany(x => x.History).WithOne(x => x.SosRequest).HasForeignKey(x => x.SosRequestId).OnDelete(DeleteBehavior.Cascade);
        request.HasMany(x => x.Recipients).WithOne(x => x.SosRequest).HasForeignKey(x => x.SosRequestId).OnDelete(DeleteBehavior.Cascade);

        var history = modelBuilder.Entity<SosRequestHistory>();
        history.ToTable("sos_request_history", "public");
        history.Property(x => x.EventType).HasMaxLength(32).IsRequired();
        history.Property(x => x.PreviousValue).HasMaxLength(1000);
        history.Property(x => x.NewValue).HasMaxLength(1000);
        history.Property(x => x.ChangedBy).HasMaxLength(200).IsRequired();
        history.Property(x => x.Note).HasMaxLength(1000);
        history.HasIndex(x => new { x.SosRequestId, x.ChangedAtUtc });

        var recipient = modelBuilder.Entity<SosAlertRecipient>();
        recipient.ToTable("sos_alert_recipients", "public");
        recipient.Property(x => x.DisplayName).HasMaxLength(100).IsRequired();
        recipient.Property(x => x.PhoneNumber).HasMaxLength(30).IsRequired();
        recipient.Property(x => x.DestinationType).HasMaxLength(24).IsRequired();
        recipient.HasOne<EmergencyContact>().WithMany().HasForeignKey(x => x.EmergencyContactId).OnDelete(DeleteBehavior.SetNull);

        var contact = modelBuilder.Entity<EmergencyContact>();
        contact.ToTable("emergency_contacts", "public");
        contact.Property(x => x.Name).HasMaxLength(100).IsRequired();
        contact.Property(x => x.PhoneNumber).HasMaxLength(30).IsRequired();
        contact.Property(x => x.NormalizedPhoneNumber).HasMaxLength(30).IsRequired();
        contact.Property(x => x.Relationship).HasMaxLength(60);
        contact.HasIndex(x => new { x.UserId, x.NormalizedPhoneNumber }).IsUnique();
        contact.HasIndex(x => x.UserId);
        contact.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }

    private static void ConfigureSnakeCase(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder entity)
    {
        foreach (var property in entity.Metadata.GetProperties())
        {
            var name = property.Name;
            property.SetColumnName(System.Text.RegularExpressions.Regex.Replace(name, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant());
        }
    }

    private static void ConfigureDonationLogistics(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new DonationConfiguration());
        modelBuilder.ApplyConfiguration(new DonationItemConfiguration());
        modelBuilder.ApplyConfiguration(new DonationStatusHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new ReliefHubConfiguration());
        modelBuilder.ApplyConfiguration(new InventoryItemConfiguration());
        modelBuilder.ApplyConfiguration(new InventoryReceiptConfiguration());
        modelBuilder.ApplyConfiguration(new InventoryAllocationConfiguration());
        modelBuilder.ApplyConfiguration(new InventoryTransferConfiguration());
        modelBuilder.ApplyConfiguration(new InventoryTransactionConfiguration());
        modelBuilder.ApplyConfiguration(new ReliefDeliveryConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryAssignmentConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryItemConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryStatusHistoryConfiguration());
        modelBuilder.ApplyConfiguration(new DeliveryConfirmationConfiguration());
        modelBuilder.ApplyConfiguration(new PickupCredentialConfiguration());
        modelBuilder.ApplyConfiguration(new VolunteerPresenceConfiguration());
        modelBuilder.ApplyConfiguration(new RequestScreeningResultConfiguration());
        modelBuilder.ApplyConfiguration(new RequestScreeningFlagConfiguration());
        modelBuilder.ApplyConfiguration(new RequestScreeningReviewConfiguration());
    }

    private static void ConfigureRescueLink(ModelBuilder modelBuilder)
    {
        var disaster = modelBuilder.Entity<DisasterInformation>();
        disaster.Property(x => x.TitleEnglish).HasMaxLength(200).IsRequired();
        disaster.Property(x => x.TitleSinhala).HasMaxLength(200).IsRequired();
        disaster.Property(x => x.TitleTamil).HasMaxLength(200).IsRequired();
        disaster.Property(x => x.ContentEnglish).HasMaxLength(10000).IsRequired();
        disaster.Property(x => x.ContentSinhala).HasMaxLength(10000).IsRequired();
        disaster.Property(x => x.ContentTamil).HasMaxLength(10000).IsRequired();
        disaster.Property(x => x.Category).HasMaxLength(100).IsRequired();
        disaster.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        disaster.Property(x => x.VerificationStatus).HasConversion<int>();
        disaster.Property(x => x.PublicationStatus).HasConversion<int>();
        disaster.HasIndex(x => new { x.PublicationStatus, x.VerificationStatus, x.ExpiresAt });

        var preparedness = modelBuilder.Entity<DisasterPreparednessGuidance>();
        preparedness.Property(x => x.TitleEnglish).HasMaxLength(200).IsRequired();
        preparedness.Property(x => x.TitleSinhala).HasMaxLength(200).IsRequired();
        preparedness.Property(x => x.TitleTamil).HasMaxLength(200).IsRequired();
        preparedness.Property(x => x.ContentEnglish).HasMaxLength(10000).IsRequired();
        preparedness.Property(x => x.ContentSinhala).HasMaxLength(10000).IsRequired();
        preparedness.Property(x => x.ContentTamil).HasMaxLength(10000).IsRequired();
        preparedness.Property(x => x.Category).HasMaxLength(100).IsRequired();
        preparedness.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        preparedness.Property(x => x.VerificationStatus).HasConversion<int>();
        preparedness.Property(x => x.PublicationStatus).HasConversion<int>();
        preparedness.HasOne(x => x.DisasterInformation)
            .WithMany(x => x.PreparednessGuidance)
            .HasForeignKey(x => x.DisasterInformationId)
            .OnDelete(DeleteBehavior.Cascade);

        var shelter = modelBuilder.Entity<Shelter>();
        shelter.Property(x => x.Name).HasMaxLength(200).IsRequired();
        shelter.Property(x => x.Address).HasMaxLength(1000);
        shelter.Property(x => x.ContactName).HasMaxLength(100);
        shelter.Property(x => x.ContactPhone).HasMaxLength(30);
        shelter.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        shelter.Property(x => x.FacilitiesJson).HasColumnType("text");
        shelter.ToTable(t => t.HasCheckConstraint("CK_Shelter_Capacity", "\"AvailablePlaces\" <= \"Capacity\""));
        shelter.HasOne(x => x.EvacuationGuidance)
            .WithOne(x => x.Shelter)
            .HasForeignKey<EvacuationGuidance>(x => x.ShelterId)
            .OnDelete(DeleteBehavior.Cascade);

        var guidance = modelBuilder.Entity<EvacuationGuidance>();
        guidance.Property(x => x.ContentEnglish).HasMaxLength(5000).IsRequired();
        guidance.Property(x => x.ContentSinhala).HasMaxLength(5000).IsRequired();
        guidance.Property(x => x.ContentTamil).HasMaxLength(5000).IsRequired();
        guidance.Property(x => x.SourceAttribution).HasMaxLength(500).IsRequired();
        guidance.HasIndex(x => x.ShelterId).IsUnique();

        var relief = modelBuilder.Entity<ReliefRequest>();
        relief.Property(x => x.OwnerId).HasMaxLength(200);
        relief.Property(x => x.LocationDescription).HasMaxLength(1000).IsRequired();
        relief.Property(x => x.AdminNotes).HasMaxLength(2000);
        relief.Property(x => x.Urgency).HasConversion<int>();
        relief.Property(x => x.Status).HasConversion<int>();
        relief.HasIndex(x => new { x.OwnerId, x.CreatedAt });
        relief.HasIndex(x => new { x.OwnerGuestId, x.CreatedAt });
        relief.HasIndex(x => new { x.Status, x.Urgency, x.CreatedAt });
        relief.HasOne<GuestAccount>().WithMany().HasForeignKey(x => x.OwnerGuestId).OnDelete(DeleteBehavior.Restrict);
        relief.ToTable(t => t.HasCheckConstraint(
            "CK_ReliefRequests_ExactlyOneOwner",
            "(\"OwnerId\" IS NOT NULL AND \"OwnerGuestId\" IS NULL) OR (\"OwnerId\" IS NULL AND \"OwnerGuestId\" IS NOT NULL)"));
        relief.HasMany(x => x.Items).WithOne(x => x.ReliefRequest).HasForeignKey(x => x.ReliefRequestId).OnDelete(DeleteBehavior.Cascade);
        relief.HasMany(x => x.StatusHistory).WithOne(x => x.ReliefRequest).HasForeignKey(x => x.ReliefRequestId).OnDelete(DeleteBehavior.Cascade);

        var item = modelBuilder.Entity<ReliefRequestItem>();
        item.Property(x => x.Category).HasMaxLength(100).IsRequired();
        item.Property(x => x.ItemName).HasMaxLength(200).IsRequired();
        item.Property(x => x.Unit).HasMaxLength(30).IsRequired();
        item.Property(x => x.Quantity).HasPrecision(12, 2);

        var history = modelBuilder.Entity<ReliefRequestStatusHistory>();
        history.Property(x => x.ChangedBy).HasMaxLength(200).IsRequired();
        history.Property(x => x.Note).HasMaxLength(1000);
        history.Property(x => x.PreviousStatus).HasConversion<int?>();
        history.Property(x => x.NewStatus).HasConversion<int>();
        history.HasIndex(x => new { x.ReliefRequestId, x.ChangedAt });
    }
}

