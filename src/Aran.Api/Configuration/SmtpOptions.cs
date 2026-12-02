namespace Aran.Api.Configuration;

public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";
    public const int DefaultPort = 587;

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = DefaultPort;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}
