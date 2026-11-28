using System.Data;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Services;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace Aran.Api.Modules.NearFix.Providers;

public enum ReminderSubmission { Submitted, NotSubmitted, Uncertain }
public interface IProviderReminderSender
{
    Task<ReminderSubmission> SubmitAsync(string recipient, CancellationToken ct);
}

public sealed class ProviderReminderSender(IEmailSender sender) : IProviderReminderSender
{
    public async Task<ReminderSubmission> SubmitAsync(string recipient, CancellationToken ct)
    {
        if (!MailboxAddress.TryParse(recipient, out _)) return ReminderSubmission.NotSubmitted;
        ct.ThrowIfCancellationRequested();
        try
        {
            await sender.SendEmailAsync(recipient, "Confirm your NearFix provider interest",
                "You have been Offline for 14 days. Sign in to NearFix and confirm continued interest within seven days to keep your provider profile active. You may remain Offline. Your customer account is unaffected.", ct);
            return ReminderSubmission.Submitted;
        }
        catch (Exception)
        {
            // The existing sender cannot distinguish a rejection from a lost acknowledgement.
            // Never retry an ambiguous send or start a deactivation deadline from it.
            return ReminderSubmission.Uncertain;
        }
    }
}

public sealed class ProviderInactivityProcessor(AranDbContext db, ProviderAvailabilityStore store,
    IProviderJobState jobs, IProviderReminderSender sender, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task ProcessAsync(Guid providerId, CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        Guid? attemptId = null;
        string? recipient = null;
        await using (var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct))
        {
            var provider = await store.LockAsync(providerId, ct);
            if (provider is null || !provider.IsActive || provider.IsAvailable
                || provider.VerificationStatus != ProviderVerificationStatus.Verified
                || provider.OfflineSinceUtc is null || provider.InactivityCycleId is null
                || provider.OfflineSinceUtc.Value.AddDays(14) > Now
                || !await store.EligibleAccountAsync(provider.UserId, ct)) return;
            var work = await jobs.ReadAsync(providerId, ct);
            if (!work.IsKnown || work.ActiveJobId.HasValue) return;
            var reminder = await db.ProviderInactivityReminders.SingleOrDefaultAsync(x => x.ProviderId == providerId
                && x.CycleId == provider.InactivityCycleId, ct);
            if (reminder?.Status == "Submitted")
            {
                if (reminder.ConfirmedAtUtc is null && reminder.SubmittedAtUtc!.Value.AddDays(7) <= Now)
                {
                    provider.IsActive = false; provider.DeactivationReason = "Inactivity";
                    provider.UpdatedAt = ServiceCategories.ServiceCatalog.Later(Now, provider.UpdatedAt);
                    await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
                }
                return;
            }
            if (reminder is not null && (reminder.Status != "Pending" || reminder.AttemptCount >= 3
                || reminder.NextAttemptAtUtc > Now)) return;
            if (reminder is null)
            {
                reminder = new() { ReminderId = Guid.NewGuid(), ProviderId = providerId, CycleId = provider.InactivityCycleId.Value,
                    OfflineSinceUtc = provider.OfflineSinceUtc.Value, CreatedAtUtc = Now };
                db.ProviderInactivityReminders.Add(reminder);
            }
            reminder.Status = "Sending"; reminder.AttemptCount++; reminder.NextAttemptAtUtc = null;
            var attempt = new ProviderReminderAttempt { AttemptId = Guid.NewGuid(), ReminderId = reminder.ReminderId,
                Number = reminder.AttemptCount, StartedAtUtc = Now };
            db.ProviderReminderAttempts.Add(attempt); attemptId = attempt.AttemptId;
            recipient = await db.Users.Where(x => x.UserId == provider.UserId).Select(x => x.LoginIdentifier).SingleAsync(ct);
            await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        }

        // Claim is durable BEFORE the external effect. A crash leaves Sending/Started,
        // never an automatically retried send. No deadline exists until success is durable.
        ReminderSubmission result;
        try { result = await sender.SubmitAsync(recipient!, ct); }
        catch (Exception) { result = ReminderSubmission.Uncertain; }
        db.ChangeTracker.Clear();
        await using var completion = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await store.LockAsync(providerId, ct);
        var savedAttempt = await db.ProviderReminderAttempts.SingleAsync(x => x.AttemptId == attemptId, ct);
        var savedReminder = await db.ProviderInactivityReminders.SingleAsync(x => x.ReminderId == savedAttempt.ReminderId, ct);
        if (savedAttempt.Status != "Started" || savedReminder.Status != "Sending") return;
        savedAttempt.CompletedAtUtc = Now;
        switch (result)
        {
            case ReminderSubmission.Submitted:
                savedAttempt.Status = savedReminder.Status = "Submitted";
                savedReminder.SubmittedAtUtc = Now;
                break;
            case ReminderSubmission.NotSubmitted:
                savedAttempt.Status = "Failed";
                savedReminder.Status = savedReminder.AttemptCount < 3 ? "Pending" : "Failed";
                savedReminder.NextAttemptAtUtc = savedReminder.AttemptCount < 3 ? Now.AddHours(savedReminder.AttemptCount) : null;
                break;
            default:
                savedAttempt.Status = savedReminder.Status = "Uncertain";
                break;
        }
        await db.SaveChangesAsync(ct); await completion.CommitAsync(ct);
    }
}
