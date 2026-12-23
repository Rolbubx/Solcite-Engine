# Builds the editor's Windows installer: publishes the editor, then packs it into
# installer/bin/Release/SolciteEngine-Editor-win-x64.msi.
#   ./installer/build-msi.ps1                     version from SolciteEngine.csproj
#   ./installer/build-msi.ps1 -Version 1.2.3      that version
param([string]$Version)

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$csproj = Join-Path $root "SolciteEngine\SolciteEngine.csproj"
if (-not $Version) { $Version = ([xml](Get-Content $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }

$editor = Join-Path $root "out\editor"
if (Test-Path $editor) { Remove-Item $editor -Recurse -Force }

dotnet publish $csproj -c Editor -r win-x64 --self-contained false "-p:Version=$Version" -o $editor
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

dotnet build (Join-Path $PSScriptRoot "SolciteEngine.Installer.wixproj") -c Release "-p:EditorDir=$editor" "-p:ProductVersion=$Version"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`nInstaller: $(Join-Path $PSScriptRoot 'bin\Release\SolciteEngine-Editor-win-x64.msi')"
