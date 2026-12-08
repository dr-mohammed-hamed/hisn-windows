<#
.SYNOPSIS
    Publishes Hisn.Service, Hisn.Watchdog, and Hisn.UI into a unified flat win-x64 Release folder
    and builds the WiX v5 MSI installer + SHA256SUMS.txt.
.NOTES
    Uses WixToolset.Sdk/5.0.2 directly via `dotnet build` (no global `wix` tool required).
#>
[CmdletBinding()]
param(
    [string]$RuntimeIdentifier = "win-x64",
    [string]$Configuration = "Release",
    [string]$OutputDir = "",
    [switch]$RunTests,
    [switch]$PublishOnly,
    [switch]$PackageOnly
)

if ($PublishOnly -and $PackageOnly) {
    throw "Cannot specify both -PublishOnly and -PackageOnly."
}

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$ArtifactsRoot = Join-Path $RepoRoot "artifacts"
$PublishDir = Join-Path $ArtifactsRoot "publish\$RuntimeIdentifier"
$InstallerOutDir = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    Join-Path $ArtifactsRoot "installer"
} else {
    $OutputDir
}

# Read & validate 3-part version from Directory.Build.props
$BuildPropsPath = Join-Path $RepoRoot "Directory.Build.props"
[xml]$BuildProps = Get-Content -Path $BuildPropsPath -Encoding UTF8
$Version = ($BuildProps.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1).Trim()
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Directory.Build.props <Version> must be 3-part X.Y.Z for MSI MajorUpgrade compatibility (found: '$Version')."
}

if ($RunTests) {
    Write-Host "[1/4] Building and testing Hisn.sln ($Configuration)..." -ForegroundColor Cyan
    dotnet build (Join-Path $RepoRoot "Hisn.sln") -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "dotnet build Hisn.sln failed." }

    dotnet test (Join-Path $RepoRoot "Hisn.sln") -c $Configuration --no-build --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet test Hisn.sln failed." }
}

if (-not $PackageOnly) {
    if (Test-Path $PublishDir) { Remove-Item -Recurse -Force $PublishDir }
    New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

    Write-Host "Publishing Hisn v$Version into unified directory ($RuntimeIdentifier / $Configuration)..." -ForegroundColor Cyan

    $projects = @(
        "src\Hisn.Service\Hisn.Service.csproj",
        "src\Hisn.Watchdog\Hisn.Watchdog.csproj",
        "src\Hisn.UI\Hisn.UI.csproj"
    )

    foreach ($proj in $projects) {
        $projPath = Join-Path $RepoRoot $proj
        Write-Host "  - Publishing $proj..." -ForegroundColor White
        dotnet publish $projPath -c $Configuration -r $RuntimeIdentifier --self-contained true -o $PublishDir --nologo -v minimal
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish $proj failed." }
    }
}

if ($PublishOnly) {
    Write-Host "PublishOnly completed: $PublishDir" -ForegroundColor Green
    exit 0
}

New-Item -ItemType Directory -Force -Path $InstallerOutDir | Out-Null

Write-Host "Building WiX v5 MSI installer..." -ForegroundColor Cyan
$WixProj = Join-Path $PSScriptRoot "Hisn.Installer.wixproj"
$NormalizedOutDir = $InstallerOutDir.TrimEnd('\', '/')
$OutputName = "Hisn-$RuntimeIdentifier"
dotnet build $WixProj -c $Configuration `
    -p:PublishDir="$PublishDir" `
    -p:RepoRoot="$RepoRoot" `
    -p:OutputName="$OutputName" `
    -p:OutputPath="$NormalizedOutDir/"
if ($LASTEXITCODE -ne 0) { throw "WiX MSI build failed." }

$BuiltMsi = Join-Path $InstallerOutDir "$OutputName.msi"
$VersionedMsi = Join-Path $InstallerOutDir "Hisn-v$Version-$RuntimeIdentifier.msi"
if (-not (Test-Path $BuiltMsi)) {
    throw "Expected MSI not found at $BuiltMsi"
}

Move-Item -Force $BuiltMsi $VersionedMsi

# Generate SHA256SUMS.txt
$ChecksumPath = Join-Path $InstallerOutDir "SHA256SUMS.txt"
$Hash = (Get-FileHash $VersionedMsi -Algorithm SHA256).Hash.ToLowerInvariant()
$MsiLeaf = Split-Path -Leaf $VersionedMsi
Set-Content -Path $ChecksumPath -Value "$Hash  $MsiLeaf" -Encoding UTF8

$SizeMb = [math]::Round((Get-Item $VersionedMsi).Length / 1MB, 2)
Write-Host ""
Write-Host "MSI built successfully:" -ForegroundColor Green
Write-Host "  File   : $VersionedMsi ($SizeMb MB)" -ForegroundColor Gray
Write-Host "  SHA256 : $Hash" -ForegroundColor Gray
Write-Host "  Sums   : $ChecksumPath" -ForegroundColor Gray
