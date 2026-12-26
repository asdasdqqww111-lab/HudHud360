# هدهد ٣٦٠ — build and package (Windows PowerShell 5+ / pwsh).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$ver = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$pub = Join-Path $root 'artifacts\publish\HudHud360'
$rel = Join-Path $root 'release'
$payload = Join-Path $root 'src\HudHud360.Installer\Payload\app.zip'
Remove-Item (Join-Path $root 'artifacts'), $rel -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $rel, (Split-Path $payload) | Out-Null

& dotnet test tests\HudHud360.Tests -c Release --logger "trx;LogFileName=results.trx"
if ($LASTEXITCODE -ne 0) { throw 'Tests failed - packaging aborted.' }
& dotnet publish src\HudHud360.App -c Release -r win-x64 --self-contained true -p:DebugType=none -o $pub
if ($LASTEXITCODE -ne 0) { throw 'Publish failed: app.' }
foreach ($proj in 'src\HudHud360.PluginHost', 'src\HudHud360.Agent') {
    & dotnet publish $proj -c Release -r win-x64 --self-contained true -p:DebugType=none -o $pub
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $proj" }
}
& python scripts\gen-notices.py
if ($LASTEXITCODE -ne 0) { throw 'License notice generation failed.' }
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $pub
Copy-Item (Join-Path $root 'licenses') (Join-Path $pub 'licenses') -Recurse

$required = 'HudHud360.exe','HudHud360.dll','HudHud360.deps.json','HudHud360.runtimeconfig.json','HudHud360.PluginHost.exe','HudHud360.Agent.exe'
foreach ($file in $required) {
    $path = Join-Path $pub $file
    if (-not (Test-Path $path -PathType Leaf) -or ((Get-Item $path).Length -eq 0)) { throw "Missing required publish file: $file" }
}
Remove-Item $payload -Force -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $pub '*') -DestinationPath $payload -CompressionLevel Optimal

Add-Type -AssemblyName System.IO.Compression.FileSystem
function Assert-Zip([string]$path, [string[]]$requiredFiles) {
    $archive = [System.IO.Compression.ZipFile]::OpenRead($path)
    try {
        $names = @($archive.Entries | Where-Object { $_.Length -gt 0 } | ForEach-Object { $_.FullName.Replace('\','/').TrimEnd('/') })
        foreach ($name in $names) {
            if ($name.StartsWith('/') -or (($name -split '/') | Where-Object { $_ -eq '.' -or $_ -eq '..' -or $_ -match ':' })) { throw "Unsafe path in package $path`: $name" }
        }
        foreach ($file in ($requiredFiles | ForEach-Object { $_.Replace('\','/') })) { if ($names -notcontains $file) { throw "Package $path is missing $file" } }
    } finally { $archive.Dispose() }
}
Assert-Zip $payload $required

$installerDir = Join-Path $root 'artifacts\installer'
& dotnet publish src\HudHud360.Installer -c Release -r win-x64 --self-contained true -p:DebugType=none -o $installerDir
if ($LASTEXITCODE -ne 0) { throw 'Installer publish failed (embedded Payload/app.zip is required).' }
$setup = Join-Path $rel "HudHud360-$ver-setup.zip"
Compress-Archive -Path (Join-Path $installerDir '*') -DestinationPath $setup -CompressionLevel Optimal
Assert-Zip $setup @('HudHud360-Setup.exe','HudHud360-Setup.dll')

$portable = Join-Path $root 'artifacts\portable\HudHud360'
New-Item -ItemType Directory -Force (Split-Path $portable) | Out-Null
Copy-Item $pub $portable -Recurse
Set-Content (Join-Path $portable 'portable.flag') 'هدهد ٣٦٠ — الوضع المحمول: تُحفظ البيانات في المجلد HudHud360Data بجوار HudHud360.exe' -Encoding UTF8
Copy-Item (Join-Path $root 'docs\README-Portable.txt') $portable
$zip = Join-Path $rel "HudHud360-$ver-win-x64-portable.zip"
Compress-Archive -Path $portable -DestinationPath $zip -CompressionLevel Optimal
Assert-Zip $zip @('HudHud360\HudHud360.exe','HudHud360\HudHud360.PluginHost.exe','HudHud360\HudHud360.Agent.exe')
Get-FileHash $zip, $setup, $payload -Algorithm SHA256 | ForEach-Object { "$($_.Hash)  $($_.Path)" } | Set-Content (Join-Path $rel "checksums-$ver.txt")
Write-Host "Done -> $zip and $setup"
