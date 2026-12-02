namespace Aran.Api.Services;

public interface IEmailOtpService
{
    TimeSpan ValidityPeriod { get; }

    int MaximumFailedAttempts { get; }

    TimeSpan ResendCooldown { get; }

    GeneratedEmailOtp Generate(Guid userId);

    bool Verify(Guid userId, string otp, ReadOnlySpan<byte> expectedHash);
    GeneratedEmailOtp GenerateRegistration(Guid userId);
    bool VerifyRegistration(Guid userId, string otp, ReadOnlySpan<byte> expectedHash);
    GeneratedEmailOtp GenerateRecovery(Guid userId);
    bool VerifyRecovery(Guid userId, string otp, ReadOnlySpan<byte> expectedHash);
}

/// <summary>
/// Transient OTP material for delivery. Persist only <see cref="OtpHash"/>;
/// use <see cref="OtpCode"/> only to deliver the code to its recipient.
/// </summary>
public sealed record GeneratedEmailOtp(
    string OtpCode,
    byte[] OtpHash,
    DateTimeOffset ExpiresAtUtc);
