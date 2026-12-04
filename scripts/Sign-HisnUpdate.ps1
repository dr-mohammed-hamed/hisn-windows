<#
.SYNOPSIS
    Packages and signs a Hisn Windows update directory into a .hisnup archive using ECDSA P-384 + SHA-384.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$SourceDir,

    [Parameter(Mandatory = $true)]
    [string]$OutputPackagePath,

    [Parameter(Mandatory = $true)]
    [string]$Version,

    [string]$ManifestOutputPath = "",
    [string]$DownloadUrl = "",
    [string]$ReleaseNotes = "",
    [switch]$Mandatory,
    [string]$PrivateKeyPath = "",
    [string]$Passphrase = ""
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($PrivateKeyPath)) {
    $PrivateKeyPath = Join-Path $repoRoot ".secrets\hisn-signing-private.pem"
}
if ([string]::IsNullOrWhiteSpace($Passphrase)) {
    $passphraseFile = Join-Path $repoRoot ".secrets\hisn-signing-passphrase.txt"
    if (-not (Test-Path $passphraseFile)) {
        throw "Passphrase file not found at '$passphraseFile' and -Passphrase was not provided."
    }
    $Passphrase = (Get-Content -Path $passphraseFile -Raw -Encoding UTF8).Trim()
}

if (-not (Test-Path $SourceDir -PathType Container)) {
    throw "SourceDir '$SourceDir' does not exist."
}
if (-not (Test-Path $PrivateKeyPath -PathType Leaf)) {
    throw "PrivateKeyPath '$PrivateKeyPath' does not exist."
}

$resolvedSourceDir = (Resolve-Path $SourceDir).Path
$outputDir = Split-Path -Parent ([System.IO.Path]::GetFullPath($OutputPackagePath))
if (-not [string]::IsNullOrWhiteSpace($outputDir)) {
    New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
}
if (-not [string]::IsNullOrWhiteSpace($ManifestOutputPath)) {
    $manifestDir = Split-Path -Parent ([System.IO.Path]::GetFullPath($ManifestOutputPath))
    if (-not [string]::IsNullOrWhiteSpace($manifestDir)) {
        New-Item -ItemType Directory -Path $manifestDir -Force | Out-Null
    }
}

$csSource = @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length < 9)
{
    Console.Error.WriteLine("Invalid arguments.");
    return 1;
}

string sourceDir = Path.GetFullPath(args[0]);
string outputPackagePath = Path.GetFullPath(args[1]);
string version = args[2];
string manifestOutputPath = args[3];
string downloadUrl = args[4];
string? releaseNotes = string.IsNullOrEmpty(args[5]) ? null : args[5];
bool isMandatory = bool.Parse(args[6]);
string privateKeyPath = Path.GetFullPath(args[7]);
string passphrase = args[8];

const string signatureAlgorithm = "ECDSA-P384-SHA384";
DateTimeOffset releasedAtUtc = DateTimeOffset.UtcNow;

var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
string[] allFiles = Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories);
Array.Sort(allFiles, StringComparer.Ordinal);

foreach (string filePath in allFiles)
{
    string relativePath = Path.GetRelativePath(sourceDir, filePath).Replace('\\', '/');
    using FileStream fs = File.OpenRead(filePath);
    byte[] hashBytes = SHA256.HashData(fs);
    files[relativePath] = Convert.ToHexStringLower(hashBytes);
}

byte[] canonicalPayloadUtf8;
using (var ms = new MemoryStream())
{
    using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
    {
        writer.WriteStartObject();
        writer.WriteStartObject("Files");
        foreach (KeyValuePair<string, string> kvp in files)
        {
            writer.WriteString(kvp.Key, kvp.Value);
        }
        writer.WriteEndObject();
        writer.WriteBoolean("IsMandatorySecurityUpdate", isMandatory);
        if (releaseNotes is null)
        {
            writer.WriteNull("ReleaseNotes");
        }
        else
        {
            writer.WriteString("ReleaseNotes", releaseNotes);
        }
        writer.WriteString("ReleasedAtUtc", releasedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        writer.WriteString("TargetVersion", version);
        writer.WriteEndObject();
    }
    canonicalPayloadUtf8 = ms.ToArray();
}

string encryptedPem = File.ReadAllText(privateKeyPath, Encoding.UTF8);
using ECDsa ecdsa = ECDsa.Create();
ecdsa.ImportFromEncryptedPem(encryptedPem, passphrase);
byte[] signatureBytes = ecdsa.SignData(
    canonicalPayloadUtf8,
    HashAlgorithmName.SHA384,
    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
string signatureBase64 = Convert.ToBase64String(signatureBytes);

byte[] manifestJsonBytes;
using (var manifestMs = new MemoryStream())
{
    using (var writer = new Utf8JsonWriter(manifestMs, new JsonWriterOptions { Indented = true }))
    {
        writer.WriteStartObject();
        writer.WriteString("TargetVersion", version);
        writer.WriteString("ReleasedAtUtc", releasedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        writer.WriteBoolean("IsMandatorySecurityUpdate", isMandatory);
        if (releaseNotes is null)
        {
            writer.WriteNull("ReleaseNotes");
        }
        else
        {
            writer.WriteString("ReleaseNotes", releaseNotes);
        }
        writer.WriteStartObject("Files");
        foreach (KeyValuePair<string, string> kvp in files)
        {
            writer.WriteString(kvp.Key, kvp.Value);
        }
        writer.WriteEndObject();
        writer.WriteString("SignatureAlgorithm", signatureAlgorithm);
        writer.WriteString("SignatureBase64", signatureBase64);
        writer.WriteEndObject();
    }
    manifestJsonBytes = manifestMs.ToArray();
}

if (File.Exists(outputPackagePath))
{
    File.Delete(outputPackagePath);
}

using (var zipStream = File.Create(outputPackagePath))
using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create))
{
    ZipArchiveEntry manifestEntry = archive.CreateEntry("manifest.json", CompressionLevel.Optimal);
    using (Stream entryStream = manifestEntry.Open())
    {
        entryStream.Write(manifestJsonBytes, 0, manifestJsonBytes.Length);
    }

    foreach (string filePath in allFiles)
    {
        string relativePath = Path.GetRelativePath(sourceDir, filePath).Replace('\\', '/');
        ZipArchiveEntry payloadEntry = archive.CreateEntry("payload/" + relativePath, CompressionLevel.Optimal);
        using Stream entryStream = payloadEntry.Open();
        using FileStream fs = File.OpenRead(filePath);
        fs.CopyTo(entryStream);
    }
}

if (!string.IsNullOrWhiteSpace(manifestOutputPath))
{
    var pkgInfo = new FileInfo(outputPackagePath);
    string pkgSha256;
    using (FileStream pkgStream = File.OpenRead(outputPackagePath))
    {
        pkgSha256 = Convert.ToHexStringLower(SHA256.HashData(pkgStream));
    }

    byte[] otaBytes;
    using (var otaMs = new MemoryStream())
    {
        using (var writer = new Utf8JsonWriter(otaMs, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("TargetVersion", version);
            writer.WriteString("DownloadUrl", downloadUrl);
            writer.WriteString("Sha256Hash", pkgSha256);
            writer.WriteString("ExpectedAuthenticodeSubject", string.Empty);
            writer.WriteNumber("PackageSizeBytes", pkgInfo.Length);
            writer.WriteString("ReleasedAtUtc", releasedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteBoolean("IsMandatorySecurityUpdate", isMandatory);
            writer.WriteString("SignatureBase64", signatureBase64);
            writer.WriteString("SignatureAlgorithm", signatureAlgorithm);
            if (releaseNotes is null)
            {
                writer.WriteNull("ReleaseNotes");
            }
            else
            {
                writer.WriteString("ReleaseNotes", releaseNotes);
            }
            writer.WriteEndObject();
        }
        otaBytes = otaMs.ToArray();
    }
    File.WriteAllBytes(Path.GetFullPath(manifestOutputPath), otaBytes);
}

Console.WriteLine($"Signed package created: {outputPackagePath} ({files.Count} files)");
return 0;
'@

$tempCs = [System.IO.Path]::ChangeExtension([System.IO.Path]::GetTempFileName(), ".cs")
try {
    [System.IO.File]::WriteAllText($tempCs, $csSource, (New-Object System.Text.UTF8Encoding($false)))
    & dotnet run $tempCs -- `
        $resolvedSourceDir `
        $OutputPackagePath `
        $Version `
        $ManifestOutputPath `
        $DownloadUrl `
        $ReleaseNotes `
        ($Mandatory.IsPresent.ToString()) `
        $PrivateKeyPath `
        $Passphrase
    if ($LASTEXITCODE -ne 0) {
        throw "Package signing failed with exit code $LASTEXITCODE."
    }
}
finally {
    if (Test-Path $tempCs) {
        Remove-Item $tempCs -Force -ErrorAction SilentlyContinue
    }
}
