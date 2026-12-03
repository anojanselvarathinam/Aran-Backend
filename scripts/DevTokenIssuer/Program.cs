using System.Text;
using System.Text.Json;
using Aran.Api.Infrastructure.Security;
using Microsoft.Extensions.Configuration;

static string FindApiProjectDir()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        var candidate = Path.Combine(dir.FullName, "src", "Aran.Api");
        if (File.Exists(Path.Combine(candidate, "Aran.Api.csproj")))
            return candidate;
        dir = dir.Parent;
    }
    throw new InvalidOperationException("Could not locate src/Aran.Api from DevTokenIssuer output.");
}

var apiProject = FindApiProjectDir();
var secretIds = new[]
{
    "384ba4e1-8c79-4eae-b929-dc7f27576deb",
    "931e33fa-ff1a-403e-843c-4a66f7c287f1"
};

IConfigurationRoot config;
string? secretsPath = null;
foreach (var id in secretIds)
{
    var candidate = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "UserSecrets", id, "secrets.json");
    if (!File.Exists(candidate)) continue;
    secretsPath = candidate;
    break;
}

if (secretsPath is null)
    throw new InvalidOperationException("User Secrets file not found.");

config = new ConfigurationBuilder()
    .SetBasePath(apiProject)
    .AddJsonFile("appsettings.json", optional: true)
    .AddJsonFile("appsettings.Development.json", optional: true)
    .AddJsonFile(secretsPath, optional: false, reloadOnChange: false)
    .AddEnvironmentVariables()
    .Build();

// Normalize legacy Authentication:* secrets into Jwt:* Base64 form when needed.
var values = new Dictionary<string, string?>();
foreach (var child in config.AsEnumerable())
    values[child.Key] = child.Value;

if (string.IsNullOrWhiteSpace(values.GetValueOrDefault("Jwt:SigningKey"))
    && !string.IsNullOrWhiteSpace(values.GetValueOrDefault("Authentication:JwtSigningKey")))
{
    values["Jwt:SigningKey"] = Convert.ToBase64String(
        Encoding.UTF8.GetBytes(values["Authentication:JwtSigningKey"]!));
}
values["Jwt:Issuer"] ??= values.GetValueOrDefault("Authentication:Issuer") ?? "aran-local";
values["Jwt:Audience"] ??= values.GetValueOrDefault("Authentication:Audience") ?? "aran-api";

config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
var jwt = new RescueLinkTestTokenIssuer(config);
var userId = Guid.Parse("11111111-1111-1111-1111-111111111111");
var adminId = Guid.Parse("22222222-2222-2222-2222-222222222222");
var otherId = Guid.Parse("33333333-3333-3333-3333-333333333333");
var adminSession = Guid.Parse("44444444-4444-4444-4444-444444444444");

var payload = new
{
    issuedAtUtc = DateTime.UtcNow,
    userToken = jwt.CreateAccessToken(userId),
    adminToken = jwt.CreateAccessToken(adminId, ["admin"], adminSession),
    otherUserToken = jwt.CreateAccessToken(otherId),
    note = "Admin token includes sid; seed matching AdminSession rows before calling SharedAdmin/Admin APIs."
};

var path = Path.Combine(Path.GetTempPath(), "aran-dev-tokens.json");
await File.WriteAllTextAsync(path, JsonSerializer.Serialize(payload));
Console.WriteLine($"Wrote tokens to {path}");
