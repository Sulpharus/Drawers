# Builds dist\Drawers-<version>-portable.zip, the asset WTU installs: a self-contained single-file Drawers.exe plus the
# few native WPF libraries next to it (kept loose on purpose, so nothing is extracted to %TEMP% at start-up).
# Data goes to %APPDATA%\Drawers and %LOCALAPPDATA%\Drawers unless a drawers.datadir file sits next to the exe.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content "$root\src\Drawers\Drawers.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

dotnet test "$root\tests\Drawers.Core.Tests" -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$stage = "$root\artifacts\portable"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
dotnet publish "$root\src\Drawers" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true -p:SatelliteResourceLanguages=en -p:DebugType=none -o $stage -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force "$root\dist" | Out-Null
$zip = "$root\dist\Drawers-$version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path "$stage\*" -DestinationPath $zip
Get-Item $zip | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
