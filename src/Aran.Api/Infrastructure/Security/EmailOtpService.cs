using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aran.Api.Configuration;
using Aran.Api.Services;
using Microsoft.Extensions.Options;

namespace Aran.Api.Infrastructure.Security;

public sealed class EmailOtpService : IEmailOtpService
{
    private static ReadOnlySpan<byte> HashDomain => "Aran.EmailOtp.v1"u8;

    private readonly string _configuredHashingKey;

    public EmailOtpService(IOptions<OtpOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _configuredHashingKey = options.Value.HashingKey;
    }

    public TimeSpan ValidityPeriod => TimeSpan.FromMinutes(5);

    public int MaximumFailedAttempts => 5;

    public TimeSpan ResendCooldown => TimeSpan.FromSeconds(60);

    public GeneratedEmailOtp Generate(Guid userId)
    {
        ValidateUserId(userId);

        var otp = RandomNumberGenerator.GetInt32(0, 1_000_000)
            .ToString("D6", CultureInfo.InvariantCulture);

        return new GeneratedEmailOtp(
            otp,
            ComputeHash(userId, otp),
            DateTimeOffset.UtcNow.Add(ValidityPeriod));
    }

    public bool Verify(Guid userId, string otp, ReadOnlySpan<byte> expectedHash)
    {
        ValidateUserId(userId);

        if (!IsSixDigitOtp(otp) || expectedHash.Length != 32)
        {
            return false;
        }

        var actualHash = ComputeHash(userId, otp);
        try
        {
            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actualHash);
        }
    }

    private byte[] ComputeHash(Guid userId, string otp)
    {
        var key = DecodeAndValidateKey(_configuredHashingKey);
        try
        {
            Span<byte> message = stackalloc byte[HashDomain.Length + 16 + 6];
            HashDomain.CopyTo(message);
            userId.TryWriteBytes(message[HashDomain.Length..(HashDomain.Length + 16)]);
            Encoding.ASCII.GetBytes(otp, message[(HashDomain.Length + 16)..]);

            return HMACSHA256.HashData(key, message);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static byte[] DecodeAndValidateKey(string configuredKey)
    {
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            throw new InvalidOperationException(
                "Required OTP configuration setting 'Otp:HashingKey' is missing.");
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(configuredKey);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException(
                "Otp:HashingKey must be canonical Base64 containing at least 32 random bytes.");
        }

        if (key.Length < 32 ||
            !string.Equals(Convert.ToBase64String(key), configuredKey, StringComparison.Ordinal))
        {
            CryptographicOperations.ZeroMemory(key);
            throw new InvalidOperationException(
                "Otp:HashingKey must be canonical Base64 containing at least 32 random bytes.");
        }

        return key;
    }

    private static bool IsSixDigitOtp(string? otp)
    {
        if (otp is null || otp.Length != 6)
        {
            return false;
        }

        foreach (var character in otp)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private static void ValidateUserId(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A user ID is required.", nameof(userId));
        }
    }
}
