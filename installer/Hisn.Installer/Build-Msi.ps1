<#
.SYNOPSIS
    Publishes Hisn.Service, Hisn.Watchdog, and Hisn.UI (win-x64, Release) and builds the WiX v5 MSI installer.
.NOTES
    Requires WiX Toolset CLI v5:
      dotnet tool install --global wix --version 5.0.2
#>
[CmdletBinding()]
param(
    [string]$RuntimeIdentifier = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$RepoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
$ArtifactsRoot = Join-Path $RepoRoot "artifacts"
$PublishRoot = Join-Path $ArtifactsRoot "publish"
$InstallerOutDir = Join-Path $ArtifactsRoot "installer"

$ServicePublishDir = Join-Path $PublishRoot "service"
$WatchdogPublishDir = Join-Path $PublishRoot "watchdog"
$UiPublishDir = Join-Path $PublishRoot "ui"

if (Test-Path $PublishRoot) { Remove-Item -Recurse -Force $PublishRoot }
New-Item -ItemType Directory -Force -Path $ServicePublishDir, $WatchdogPublishDir, $UiPublishDir, $InstallerOutDir | Out-Null

# Read version from Directory.Build.props
[xml]$BuildProps = Get-Content (Join-Path $RepoRoot "Directory.Build.props")
$Version = $BuildProps.Project.PropertyGroup.Version.Trim()
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Could not determine <Version> from Directory.Build.props."
}

Write-Host "Publishing Hisn v$Version ($RuntimeIdentifier / $Configuration)..." -ForegroundColor Cyan

dotnet publish (Join-Path $RepoRoot "src\Hisn.Service\Hisn.Service.csproj") `
    -c $Configuration -r $RuntimeIdentifier --self-contained true -o $ServicePublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish Hisn.Service failed." }

dotnet publish (Join-Path $RepoRoot "src\Hisn.Watchdog\Hisn.Watchdog.csproj") `
    -c $Configuration -r $RuntimeIdentifier --self-contained true -o $WatchdogPublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish Hisn.Watchdog failed." }

dotnet publish (Join-Path $RepoRoot "src\Hisn.UI\Hisn.UI.csproj") `
    -c $Configuration -r $RuntimeIdentifier --self-contained true -o $UiPublishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish Hisn.UI failed." }

Write-Host "Building WiX v5 MSI installer..." -ForegroundColor Cyan
$WixProj = Join-Path $PSScriptRoot "Hisn.Installer.wixproj"
dotnet build $WixProj -c $Configuration `
    -p:ServicePublishDir="$ServicePublishDir" `
    -p:WatchdogPublishDir="$WatchdogPublishDir" `
    -p:UiPublishDir="$UiPublishDir" `
    -p:OutputPath="$InstallerOutDir\"
if ($LASTEXITCODE -ne 0) { throw "WiX MSI build failed. Ensure WiX v5 is installed: dotnet tool install --global wix --version 5.0.2" }

$BuiltMsi = Join-Path $InstallerOutDir "Hisn-win-x64.msi"
$VersionedMsi = Join-Path $InstallerOutDir "Hisn-v$Version-$RuntimeIdentifier.msi"
if (Test-Path $BuiltMsi) {
    Move-Item -Force $BuiltMsi $VersionedMsi
    Write-Host "MSI built successfully: $VersionedMsi" -ForegroundColor Green
} else {
    throw "Expected MSI not found at $BuiltMsi"
}
