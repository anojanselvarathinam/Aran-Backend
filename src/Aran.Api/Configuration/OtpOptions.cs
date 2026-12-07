namespace Aran.Api.Configuration;

internal static class OtpRetryPolicy
{
    // A failed or in-flight delivery still reserves the challenge briefly.
    internal static readonly TimeSpan FailedDeliveryDelay = TimeSpan.FromSeconds(30);

    internal static bool CanResend(DateTimeOffset now, DateTimeOffset createdAt,
        DateTimeOffset? sentAt, TimeSpan successfulSendCooldown)
    {
        var anchor = sentAt is { } sent && sent > createdAt ? sent : createdAt;
        return now >= anchor.Add(sentAt is null ? FailedDeliveryDelay : successfulSendCooldown);
    }
}

public sealed class OtpOptions
{
    public const string SectionName = "Otp";

    public string HashingKey { get; set; } = string.Empty;
}
