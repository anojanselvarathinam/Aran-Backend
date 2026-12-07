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
    private static ReadOnlySpan<byte> RegistrationHashDomain => "Aran.RegistrationOtp.v1"u8;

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
        => GenerateForDomain(userId, HashDomain);

    public GeneratedEmailOtp GenerateRegistration(Guid userId)
        => GenerateForDomain(userId, RegistrationHashDomain);

    public GeneratedEmailOtp GenerateRecovery(Guid userId)
        => GenerateForDomain(userId, "Aran.PasswordRecovery.v1"u8);

    public bool VerifyRecovery(Guid userId, string otp, ReadOnlySpan<byte> expectedHash)
        => VerifyForDomain(userId, otp, expectedHash, "Aran.PasswordRecovery.v1"u8);

    private GeneratedEmailOtp GenerateForDomain(Guid userId, ReadOnlySpan<byte> domain)
    {
        ValidateUserId(userId);

        var otp = RandomNumberGenerator.GetInt32(0, 1_000_000)
            .ToString("D6", CultureInfo.InvariantCulture);

        return new GeneratedEmailOtp(
            otp,
            ComputeHash(userId, otp, domain),
            DateTimeOffset.UtcNow.Add(ValidityPeriod));
    }

    public bool Verify(Guid userId, string otp, ReadOnlySpan<byte> expectedHash)
        => VerifyForDomain(userId, otp, expectedHash, HashDomain);

    public bool VerifyRegistration(Guid userId, string otp, ReadOnlySpan<byte> expectedHash)
        => VerifyForDomain(userId, otp, expectedHash, RegistrationHashDomain);

    private bool VerifyForDomain(Guid userId, string otp, ReadOnlySpan<byte> expectedHash, ReadOnlySpan<byte> domain)
    {
        ValidateUserId(userId);

        if (!IsSixDigitOtp(otp) || expectedHash.Length != 32)
        {
            return false;
        }

        var actualHash = ComputeHash(userId, otp, domain);
        try
        {
            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actualHash);
        }
    }

    private byte[] ComputeHash(Guid userId, string otp, ReadOnlySpan<byte> domain)
    {
        var key = DecodeAndValidateKey(_configuredHashingKey);
        try
        {
            Span<byte> message = stackalloc byte[domain.Length + 16 + 6];
            domain.CopyTo(message);
            userId.TryWriteBytes(message[domain.Length..(domain.Length + 16)]);
            Encoding.ASCII.GetBytes(otp, message[(domain.Length + 16)..]);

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
