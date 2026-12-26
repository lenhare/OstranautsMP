param(
    [string]$GameDir = $env:OSTRANAUTS_DIR
)

$ErrorActionPreference = "Stop"
if ([string]::IsNullOrWhiteSpace($GameDir)) {
    $GameDir = "D:\SteamLibrary\steamapps\common\Ostranauts"
}
$env:OSTRANAUTS_DIR = $GameDir
$env:PATH = "C:\Program Files\dotnet;" + $env:PATH

$repoRoot = $PSScriptRoot

Write-Host "0) Building OstranautsMultiInstance (Release)..." -ForegroundColor Cyan
dotnet build "$repoRoot\src\OstranautsMultiInstance\OstranautsMultiInstance.csproj" -c Release -p:GameDir="$GameDir"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`n1) Building OstranautsMultiplayer (Release)..." -ForegroundColor Cyan
dotnet build "$repoRoot\src\OstranautsMultiplayer\OstranautsMultiplayer.csproj" -c Release -p:GameDir="$GameDir"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`n2) Running Automated Verification Suite..." -ForegroundColor Cyan
dotnet run --project "$repoRoot\tests\OstranautsMultiplayer.Tests\OstranautsMultiplayer.Tests.csproj" -c Release -p:GameDir="$GameDir"
exit $LASTEXITCODE
