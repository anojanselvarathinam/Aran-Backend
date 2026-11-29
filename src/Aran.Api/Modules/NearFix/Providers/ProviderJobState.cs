namespace Aran.Api.Modules.NearFix.Providers;

public sealed record ProviderJobState(bool IsKnown, Guid? ActiveJobId)
{
    public static ProviderJobState Unavailable { get; } = new(false, null);
    public static ProviderJobState None { get; } = new(true, null);
}

// Future Booking/Jobs adapters must report a single authoritative accepted active job.
// For mutations this is called under the providers row lock and transaction; job
// acceptance/completion MUST acquire that same lock and enforce a database uniqueness
// invariant across all services. A remote/cache-only lookup cannot satisfy this contract.
public interface IProviderJobState
{
    Task<ProviderJobState> ReadAsync(Guid providerId, CancellationToken ct = default);
}

public sealed class UnavailableProviderJobState : IProviderJobState
{
    public Task<ProviderJobState> ReadAsync(Guid providerId, CancellationToken ct = default)
        => Task.FromResult(ProviderJobState.Unavailable);
}

public sealed class ProviderJobStateUnavailableException : Exception;

public static class ProviderAvailabilityState
{
    public static string Resolve(Provider provider, ProviderJobState jobs)
    {
        if (!jobs.IsKnown || jobs.ActiveJobId == Guid.Empty) return "Unknown";
        if (jobs.ActiveJobId.HasValue) return "Busy";
        return provider.IsActive && provider.VerificationStatus == ProviderVerificationStatus.Verified && provider.IsAvailable
            ? "Available" : "Offline";
    }

    public static void RequireNoWork(ProviderJobState state)
    {
        if (!state.IsKnown || state.ActiveJobId == Guid.Empty) throw new ProviderJobStateUnavailableException();
        if (state.ActiveJobId.HasValue)
            throw new ServiceCategories.ServiceCatalogConflictException("Active work prevents this change.");
    }
}
