namespace Aran.Api.Configuration;

public sealed class AppsScriptOptions
{
    public const string SectionName = "AppsScript";
    public string Url { get; set; } = string.Empty;
    public string Secret { get; set; } = string.Empty;
}
