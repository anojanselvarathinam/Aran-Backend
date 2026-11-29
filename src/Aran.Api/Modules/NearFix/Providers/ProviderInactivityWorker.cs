using Aran.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aran.Api.Modules.NearFix.Providers;

public sealed class ProviderInactivityOptions
{
    public bool Enabled { get; set; }
    public int PollIntervalSeconds { get; set; } = 300;
    public int BatchSize { get; set; } = 100;
}

public sealed class ProviderInactivityWorker(IServiceScopeFactory scopes, IOptions<ProviderInactivityOptions> options,
    IHostEnvironment environment, TimeProvider clock, ILogger<ProviderInactivityWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Explicit opt-in is still ignored outside Production: no development/test mail.
        if (!options.Value.Enabled || !environment.IsProduction()) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(options.Value.PollIntervalSeconds, 30, 86400)), clock);
        do
        {
            try { await ProcessBatchAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception) { logger.LogWarning("Provider inactivity batch failed ({ErrorType}).", exception.GetType().Name); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        var cutoff = now.AddDays(-14);
        var responseCutoff = now.AddDays(-7);
        // Exclude settled/claimed/uncertain cycles so they cannot starve later batches.
        var ids = await db.Providers.AsNoTracking().Where(p => p.IsActive && !p.IsAvailable && p.OfflineSinceUtc <= cutoff
            && p.VerificationStatus == ProviderVerificationStatus.Verified && p.InactivityCycleId != null)
            .Where(p => !db.ProviderInactivityReminders.Any(r => r.ProviderId == p.ProviderId && r.CycleId == p.InactivityCycleId)
                || db.ProviderInactivityReminders.Any(r => r.ProviderId == p.ProviderId && r.CycleId == p.InactivityCycleId
                    && ((r.Status == "Pending" && r.AttemptCount < 3 && (r.NextAttemptAtUtc == null || r.NextAttemptAtUtc <= now))
                        || (r.Status == "Submitted" && r.ConfirmedAtUtc == null && r.SubmittedAtUtc <= responseCutoff))))
            .OrderBy(p => p.ProviderId).Select(p => p.ProviderId).ToArrayAsync(ct);
        // Iterate all eligible IDs in bounded processing batches; unknown-state providers
        // cannot permanently occupy the first page. Each provider has a fresh DI scope.
        foreach (var batch in ids.Chunk(Math.Clamp(options.Value.BatchSize, 1, 1000)))
            foreach (var id in batch)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var itemScope = scopes.CreateScope();
                    await itemScope.ServiceProvider.GetRequiredService<ProviderInactivityProcessor>().ProcessAsync(id, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception exception) { logger.LogWarning("Provider inactivity processing deferred ({ErrorType}).", exception.GetType().Name); }
            }
    }
}
