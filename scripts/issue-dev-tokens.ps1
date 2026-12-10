# Issues local Development JWTs using User Secrets. Writes tokens to a temp file.
# Does not print token values. Run from repo root.

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "..\src\Aran.Api\Aran.Api.csproj"
$apiRoot = Join-Path $PSScriptRoot "..\src\Aran.Api"
$outDir = Join-Path $apiRoot "bin\Debug\net10.0"

$secrets = @{}
# IMPORTANT: capture as an array — never use &(dotnet ...) or secrets can be executed/echoed.
foreach ($line in @(dotnet user-secrets list --project $project)) {
    $eq = $line.IndexOf("=")
    if ($eq -lt 0) { continue }
    $secrets[$line.Substring(0, $eq).Trim()] = $line.Substring($eq + 1).Trim()
}

$key = $secrets["Authentication:JwtSigningKey"]
$issuer = $secrets["Authentication:Issuer"]
$audience = $secrets["Authentication:Audience"]
if ([string]::IsNullOrWhiteSpace($key) -or [Text.Encoding]::UTF8.GetByteCount($key) -lt 32) {
    throw "Authentication:JwtSigningKey missing or too short in User Secrets."
}

$dlls = @(
    "Microsoft.IdentityModel.Tokens.dll",
    "System.IdentityModel.Tokens.Jwt.dll",
    "Microsoft.IdentityModel.JsonWebTokens.dll",
    "Microsoft.IdentityModel.Logging.dll",
    "Microsoft.IdentityModel.Abstractions.dll"
)
foreach ($d in $dlls) {
    $path = Join-Path $outDir $d
    if (-not (Test-Path $path)) { throw "Missing $path — build Aran.Api first." }
    Add-Type -Path $path
}

function New-DevToken([string]$subject, [string[]]$roles) {
    $claims = [System.Collections.Generic.List[System.Security.Claims.Claim]]::new()
    $claims.Add([System.Security.Claims.Claim]::new("sub", $subject))
    $claims.Add([System.Security.Claims.Claim]::new([System.Security.Claims.ClaimTypes]::NameIdentifier, $subject))
    foreach ($role in $roles) {
        $claims.Add([System.Security.Claims.Claim]::new([System.Security.Claims.ClaimTypes]::Role, $role))
    }
    $securityKey = [Microsoft.IdentityModel.Tokens.SymmetricSecurityKey]::new([Text.Encoding]::UTF8.GetBytes($key))
    $creds = [Microsoft.IdentityModel.Tokens.SigningCredentials]::new(
        $securityKey,
        [Microsoft.IdentityModel.Tokens.SecurityAlgorithms]::HmacSha256)
    $token = [System.IdentityModel.Tokens.Jwt.JwtSecurityToken]::new(
        $issuer,
        $audience,
        $claims,
        [DateTime]::UtcNow,
        [DateTime]::UtcNow.AddHours(8),
        $creds)
    return [System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler]::new().WriteToken($token)
}

$userToken = New-DevToken "dev-user-1" @()
$adminToken = New-DevToken "dev-admin-1" @("Admin")
$otherToken = New-DevToken "dev-user-2" @()

$target = Join-Path $env:TEMP "aran-dev-tokens.json"
@{
    issuedAtUtc = [DateTime]::UtcNow.ToString("o")
    userToken = $userToken
    adminToken = $adminToken
    otherUserToken = $otherToken
} | ConvertTo-Json | Set-Content -Path $target -Encoding utf8

Write-Host "Dev tokens written to: $target"
Write-Host ("Lengths user={0} admin={1} other={2}" -f $userToken.Length, $adminToken.Length, $otherToken.Length)
