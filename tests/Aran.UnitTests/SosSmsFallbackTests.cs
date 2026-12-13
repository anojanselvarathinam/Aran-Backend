using Aran.Api.Modules.RescueLink.Sos;
using Microsoft.Extensions.Options;
using Xunit;

namespace Aran.UnitTests;

public sealed class SosSmsFallbackTests
{
    private sealed class FakeSender(bool configured = true, bool accept = true) : ISosSmsSender
    {
        public List<(string To, string Message)> Sent { get; } = [];
        public bool Accept { get; set; } = accept;
        public bool IsConfigured => configured;
        public Task<bool> SendAsync(string toPhone, string message, CancellationToken ct)
        {
            Sent.Add((toPhone, message));
            return Task.FromResult(Accept);
        }
    }

    private static SosSmsFallbackService Service(int max = 10) => new(
        Options.Create(new SosSmsFallbackOptions { Recipients = ["0741602266", "0764780489"], MaxSmsPerWindow = max }),
        TimeProvider.System);

    private static SosSmsFallbackDto Dto(Guid id, params string[] recipients) => new()
    {
        ClientSmsId = id,
        Recipients = [.. recipients],
        EmergencyType = "Landslide",
        ReporterName = "Test User",
        ReporterPhone = "0771234567",
        Latitude = 6.9271,
        Longitude = 79.8612,
        LocationAccuracyMeters = 12,
        SentAtUtc = new DateTimeOffset(2026, 12, 13, 20, 15, 0, TimeSpan.Zero),
    };

    [Fact]
    public async Task Sends_to_configured_numbers_with_type_location_details_and_time()
    {
        var sender = new FakeSender();
        var result = await Service().SendAsync("user-1", Dto(Guid.NewGuid(), "0741602266", "0764780489"), sender, default);

        Assert.All(result.Results, r => Assert.Equal("SubmittedToGateway", r.Status));
        Assert.False(result.DeliveryConfirmed);
        Assert.Equal(["+94741602266", "+94764780489"], sender.Sent.Select(x => x.To));
        var text = sender.Sent[0].Message;
        Assert.Contains("Type: Landslide", text);
        Assert.Contains("Name: Test User", text);
        Assert.Contains("Phone: 0771234567", text);
        Assert.Contains("https://maps.google.com/?q=6.927100,79.861200", text);
        Assert.Contains("Time: 2026-12-14 01:45 (UTC+05:30)", text);
    }

    [Fact]
    public async Task Same_sos_never_texts_a_number_twice()
    {
        var sender = new FakeSender();
        var service = Service();
        var id = Guid.NewGuid();
        await service.SendAsync("user-1", Dto(id, "0741602266"), sender, default);
        var again = await service.SendAsync("user-1", Dto(id, "+94741602266", "0764780489"), sender, default);

        Assert.Equal("AlreadySubmitted", again.Results[0].Status);
        Assert.Equal("SubmittedToGateway", again.Results[1].Status);
        Assert.Equal(2, sender.Sent.Count);
    }

    [Fact]
    public async Task Concurrent_retries_of_one_sos_send_once()
    {
        var sender = new FakeSender();
        var service = Service();
        var id = Guid.NewGuid();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => service.SendAsync("user-1", Dto(id, "0741602266"), sender, default)));
        Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task Rejects_numbers_that_are_not_configured()
    {
        var sender = new FakeSender();
        var result = await Service().SendAsync("user-1", Dto(Guid.NewGuid(), "0711111111"), sender, default);
        Assert.Equal("RecipientNotAllowed", result.Results.Single().Status);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Gateway_failure_is_reported_and_can_be_retried()
    {
        var sender = new FakeSender(accept: false);
        var service = Service();
        var id = Guid.NewGuid();
        var first = await service.SendAsync("user-1", Dto(id, "0741602266"), sender, default);
        Assert.Equal("GatewayFailed", first.Results.Single().Status);

        sender.Accept = true;
        var retry = await service.SendAsync("user-1", Dto(id, "0741602266"), sender, default);
        Assert.Equal("SubmittedToGateway", retry.Results.Single().Status);
    }

    [Fact]
    public async Task Missing_gateway_credentials_send_nothing()
    {
        var sender = new FakeSender(configured: false);
        var result = await Service().SendAsync("user-1", Dto(Guid.NewGuid(), "0741602266"), sender, default);
        Assert.Equal("GatewayNotConfigured", result.Results.Single().Status);
        Assert.Empty(sender.Sent);
    }

    [Fact]
    public async Task Limits_gateway_sms_per_account()
    {
        var sender = new FakeSender();
        var service = Service(max: 2);
        await service.SendAsync("user-1", Dto(Guid.NewGuid(), "0741602266", "0764780489"), sender, default);
        var third = await service.SendAsync("user-1", Dto(Guid.NewGuid(), "0741602266"), sender, default);
        Assert.Equal("RateLimited", third.Results.Single().Status);
        Assert.Equal(2, sender.Sent.Count);
    }

    [Fact]
    public void Message_says_when_location_is_unavailable()
    {
        var text = SosSmsFallbackFormat.BuildMessage(new SosSmsFallbackDto { ClientSmsId = Guid.NewGuid(), Recipients = ["0741602266"], EmergencyType = "Fire" }, DateTimeOffset.UtcNow);
        Assert.Contains("Location: UNAVAILABLE", text);
        Assert.Contains("Sender details: not available", text);
    }
}
