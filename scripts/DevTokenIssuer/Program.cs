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
var secretsPath = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
    "Microsoft", "UserSecrets", "931e33fa-ff1a-403e-843c-4a66f7c287f1", "secrets.json");
var config = new ConfigurationBuilder()
    .SetBasePath(apiProject)
    .AddJsonFile("appsettings.json", optional: true)
    .AddJsonFile("appsettings.Development.json", optional: true)
    .AddJsonFile(secretsPath, optional: false, reloadOnChange: false)
    .AddEnvironmentVariables()
    .Build();

var jwt = new JwtTokenService(config);
var payload = new
{
    issuedAtUtc = DateTime.UtcNow,
    userToken = jwt.CreateAccessToken("dev-user-1"),
    adminToken = jwt.CreateAccessToken("dev-admin-1", ["Admin"]),
    otherUserToken = jwt.CreateAccessToken("dev-user-2")
};

var path = Path.Combine(Path.GetTempPath(), "aran-dev-tokens.json");
await File.WriteAllTextAsync(path, JsonSerializer.Serialize(payload));
Console.WriteLine($"Dev tokens written to: {path}");
Console.WriteLine($"Lengths user={payload.userToken.Length} admin={payload.adminToken.Length} other={payload.otherUserToken.Length}");
