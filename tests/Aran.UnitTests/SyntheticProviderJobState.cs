using System.Collections.Concurrent;
using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Services;

namespace Aran.UnitTests;

internal sealed class SyntheticProviderJobState : IProviderJobState
{
    private readonly ConcurrentDictionary<Guid, ProviderJobState> _states = new();
    public ProviderJobState Default { get; set; } = ProviderJobState.None;
    public void Set(Guid provider, ProviderJobState state) => _states[provider] = state;
    public Task<ProviderJobState> ReadAsync(Guid providerId, CancellationToken ct = default)
        => Task.FromResult(_states.GetValueOrDefault(providerId, Default));
}

internal sealed class SyntheticEmailSender : IEmailSender
{
    public Task SendEmailAsync(string recipientEmail, string subject, string messageBody, CancellationToken cancellationToken)
        => Task.CompletedTask;
}
