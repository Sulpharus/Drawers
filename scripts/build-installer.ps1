# Builds dist\DrawersSetup-<version>.exe: tests → self-contained publish (folder, no single-file
# extraction to %TEMP%) → Inno Setup.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content "$root\src\Drawers\Drawers.csproj")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup)' }

dotnet test "$root\tests\Drawers.Core.Tests" -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$publish = "$root\artifacts\publish"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish "$root\src\Drawers" -c Release -r win-x64 --self-contained true `
    -p:SatelliteResourceLanguages=en -p:DebugType=none -o $publish -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $iscc /Q "/DAppVersion=$version" "$root\installer\Drawers.iss"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-Item "$root\dist\DrawersSetup-$version.exe" | Select-Object FullName, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
