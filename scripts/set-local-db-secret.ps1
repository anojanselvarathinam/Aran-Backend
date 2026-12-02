# Sets ConnectionStrings:Default in User Secrets without echoing the password.
# Run from the repository root in your own terminal (not in chat).
# Usage:  powershell -ExecutionPolicy Bypass -File .\scripts\set-local-db-secret.ps1

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "..\src\Aran.Api\Aran.Api.csproj"

Write-Host "Isolated target: Host=localhost Port=5432 Database=aran_rescuelink_test User=aran_test_user"
Write-Host "Enter the database password for aran_test_user (input is hidden):"
$secure = Read-Host -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}

if ([string]::IsNullOrWhiteSpace($password)) {
    throw "Password was empty."
}

$cs = "Host=localhost;Port=5432;Database=aran_rescuelink_test;Username=aran_test_user;Password=$password"
dotnet user-secrets set "ConnectionStrings:Default" $cs --project $project | Out-Null

$password = $null
$cs = $null
$secure.Dispose()

Write-Host "ConnectionStrings:Default saved to User Secrets (password not logged)."
Write-Host "Verify keys (values hidden):"
dotnet user-secrets list --project $project | ForEach-Object {
    if ($_ -match '^([^=]+)=') {
        Write-Host ("  {0} : SET" -f $Matches[1].Trim())
    }
}
