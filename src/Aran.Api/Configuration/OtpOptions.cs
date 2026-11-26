namespace Aran.Api.Configuration;

public sealed class OtpOptions
{
    public const string SectionName = "Otp";

    public string HashingKey { get; set; } = string.Empty;
}
