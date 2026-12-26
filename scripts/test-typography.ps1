# Windows desktop, .NET 10 SDK. Use a fresh portable test profile, never real user data.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$previous = $env:HUDHUD_UI_RESULTS
Push-Location $root
try {
    $env:HUDHUD_UI_RESULTS = Join-Path $root ('artifacts\ui-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Force -Path $env:HUDHUD_UI_RESULTS | Out-Null
    Write-Host "Visual results: $env:HUDHUD_UI_RESULTS"
    dotnet build HudHud360.sln -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Solution build failed.' }
    dotnet test tests/HudHud360.Tests -c Release --no-build --filter 'FullyQualifiedName~UiThemeTests|FullyQualifiedName~TypographyTests|FullyQualifiedName~BrandingTests'
    if ($LASTEXITCODE -ne 0) { throw 'Resource or contrast validation failed.' }
    dotnet run --project tests/HudHud360.WindowsSmoke -c Release 2>&1 | Tee-Object -FilePath (Join-Path $env:HUDHUD_UI_RESULTS 'desktop.log')
    if ($LASTEXITCODE -ne 0) { throw 'Windows UI checks failed. Inspect desktop.log and layout-failures.txt.' }
} finally {
    $env:HUDHUD_UI_RESULTS = $previous
    Pop-Location
}
