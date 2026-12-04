<#
.SYNOPSIS
    Builds, signs, and publishes a Hisn Windows OTA release (.hisnup + version.json) to Cloudflare R2.
#>
[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$ReleaseNotes = "Release update",
    [switch]$Mandatory,
    [switch]$SkipUpload,
    [string]$BucketPath = "antiporn-releases/windows",
    [string]$PublicBaseUrl = "https://pub-e568dc85c0ec4f2fb3d1b90e310b4310.r2.dev/windows"
)

$ErrorActionPreference = "Stop"
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$BuildPropsPath = Join-Path $RepoRoot "Directory.Build.props"
$SignScriptPath = Join-Path $PSScriptRoot "Sign-HisnUpdate.ps1"

if (-not (Test-Path $BuildPropsPath -PathType Leaf)) {
    throw "Directory.Build.props not found at: $BuildPropsPath"
}
if (-not (Test-Path $SignScriptPath -PathType Leaf)) {
    throw "Sign-HisnUpdate.ps1 not found at: $SignScriptPath"
}

$normalizedBaseUrl = $PublicBaseUrl.TrimEnd('/')
$normalizedBucketPath = $BucketPath.TrimEnd('/')

# ------------------------------------------------------------------------------
# 1. Read or bump <Version>, <AssemblyVersion>, <FileVersion> in Directory.Build.props
# ------------------------------------------------------------------------------
[xml]$buildPropsXml = Get-Content -Path $BuildPropsPath -Encoding UTF8
$currentVersion = ($buildPropsXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($currentVersion)) {
    throw "تعذر قراءة <Version> من Directory.Build.props / Could not read <Version> from Directory.Build.props."
}
$currentVersion = $currentVersion.Trim()

if ([string]::IsNullOrWhiteSpace($Version)) {
    if ($currentVersion -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
        throw "صيغة الإصدار الحالي غير مدعومة للترقية التلقائية: '$currentVersion' (المتوقع X.Y.Z)."
    }
    $major = [int]$Matches[1]
    $minor = [int]$Matches[2]
    $patch = [int]$Matches[3] + 1
    $Version = "$major.$minor.$patch"
} else {
    $Version = $Version.Trim()
    if ($Version -notmatch '^\d+\.\d+\.\d+$') {
        throw "صيغة الإصدار المحددة غير صالحة: '$Version' (المتوقع X.Y.Z)."
    }
}

$fourPartVersion = "$Version.0"

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "  حِصْن للويندوز — نشر تحديث OTA للإصدار v$Version" -ForegroundColor Yellow
Write-Host "  Hisn for Windows — OTA Release Publisher (v$currentVersion -> v$Version)" -ForegroundColor Green
Write-Host "======================================================================`n" -ForegroundColor Cyan

Write-Host "[1/5] تحديث أرقام الإصدار في Directory.Build.props ($currentVersion -> $Version)..." -ForegroundColor Cyan
$propsContent = Get-Content -Path $BuildPropsPath -Raw -Encoding UTF8
$propsContent = [regex]::Replace($propsContent, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
$propsContent = [regex]::Replace($propsContent, '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$fourPartVersion</AssemblyVersion>")
$propsContent = [regex]::Replace($propsContent, '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$fourPartVersion</FileVersion>")
[System.IO.File]::WriteAllText($BuildPropsPath, $propsContent, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "    [✓] تم تحديث Version=$Version, AssemblyVersion=$fourPartVersion, FileVersion=$fourPartVersion" -ForegroundColor Green

# ------------------------------------------------------------------------------
# 2. Build self-contained win-x64 Release binaries into dist/ota-staging/v$Version
# ------------------------------------------------------------------------------
$StagingDir = Join-Path $RepoRoot "dist\ota-staging\v$Version"
if (Test-Path $StagingDir) {
    Remove-Item -Path $StagingDir -Recurse -Force
}
New-Item -ItemType Directory -Path $StagingDir -Force | Out-Null

Write-Host "`n[2/5] بناء حزم الإنتاج الذاتية (Release / win-x64 / self-contained)..." -ForegroundColor Cyan
$projects = @(
    "src\Hisn.Service\Hisn.Service.csproj",
    "src\Hisn.UI\Hisn.UI.csproj",
    "src\Hisn.Watchdog\Hisn.Watchdog.csproj"
)

foreach ($proj in $projects) {
    $projPath = Join-Path $RepoRoot $proj
    if (-not (Test-Path $projPath -PathType Leaf)) {
        throw "لم يتم العثور على ملف المشروع: $projPath"
    }
    Write-Host "    - نشر $proj ..." -ForegroundColor White
    & dotnet publish $projPath -c Release -r win-x64 --self-contained true -o $StagingDir --nologo -v quiet
    if ($LASTEXITCODE -ne 0) {
        throw "فشل بناء/نشر المشروع: $proj (رمز الخروج: $LASTEXITCODE)"
    }
}
Write-Host "    [✓] تم تجميع الملفات في: $StagingDir" -ForegroundColor Green

# ------------------------------------------------------------------------------
# 3. Package & sign .hisnup + generate version.json via Sign-HisnUpdate.ps1
# ------------------------------------------------------------------------------
$OtaOutputDir = Join-Path $RepoRoot "dist\ota"
New-Item -ItemType Directory -Path $OtaOutputDir -Force | Out-Null

$PackageFileName = "Hisn-Update-v$Version.hisnup"
$PackagePath = Join-Path $OtaOutputDir $PackageFileName
$ManifestPath = Join-Path $OtaOutputDir "version.json"
$DownloadUrl = "$normalizedBaseUrl/$PackageFileName"

Write-Host "`n[3/5] تغليف وتوقيع حزمة التحديث (ECDSA P-384 + SHA-384)..." -ForegroundColor Cyan
& $SignScriptPath `
    -SourceDir $StagingDir `
    -OutputPackagePath $PackagePath `
    -Version $Version `
    -ManifestOutputPath $ManifestPath `
    -DownloadUrl $DownloadUrl `
    -ReleaseNotes $ReleaseNotes `
    -Mandatory:$Mandatory

if ($LASTEXITCODE -ne 0) {
    throw "فشل توقيع حزمة OTA عبر Sign-HisnUpdate.ps1 (رمز الخروج: $LASTEXITCODE)"
}
if (-not (Test-Path $PackagePath -PathType Leaf) -or -not (Test-Path $ManifestPath -PathType Leaf)) {
    throw "لم يتم إنشاء ملفات المخرجات المتوقعة في $OtaOutputDir"
}

$pkgSize = (Get-Item $PackagePath).Length
Write-Host "    [✓] الحزمة الموقّعة: $PackagePath ($pkgSize bytes)" -ForegroundColor Green
Write-Host "    [✓] بيان التحديث: $ManifestPath" -ForegroundColor Green

# ------------------------------------------------------------------------------
# 4. Upload to Cloudflare R2 (unless -SkipUpload)
# ------------------------------------------------------------------------------
if ($SkipUpload) {
    Write-Host "`n[4/5] تم تخطي الرفع إلى Cloudflare R2 (-SkipUpload)." -ForegroundColor Yellow
    Write-Host "[5/5] تم تخطي التحقق عبر الشبكة (-SkipUpload)." -ForegroundColor Yellow
} else {
    Write-Host "`n[4/5] رفع الحزمة وبيان الإصدار إلى Cloudflare R2..." -ForegroundColor Cyan

    Write-Host "    - رفع $PackageFileName -> $normalizedBucketPath/$PackageFileName" -ForegroundColor White
    & wrangler r2 object put "$normalizedBucketPath/$PackageFileName" --file $PackagePath --remote --content-type "application/octet-stream"
    if ($LASTEXITCODE -ne 0) {
        throw "فشل رفع الحزمة $PackageFileName إلى Cloudflare R2 (رمز الخروج: $LASTEXITCODE)"
    }

    Write-Host "    - رفع version.json -> $normalizedBucketPath/version.json" -ForegroundColor White
    & wrangler r2 object put "$normalizedBucketPath/version.json" --file $ManifestPath --remote --content-type "application/json" --cache-control "no-cache, no-store, must-revalidate"
    if ($LASTEXITCODE -ne 0) {
        throw "فشل رفع version.json إلى Cloudflare R2 (رمز الخروج: $LASTEXITCODE)"
    }
    Write-Host "    [✓] تم الرفع بنجاح إلى Cloudflare R2." -ForegroundColor Green

    # --------------------------------------------------------------------------
    # 5. Verify public version.json endpoint returns HTTP 200
    # --------------------------------------------------------------------------
    $verifyUrl = "$normalizedBaseUrl/version.json"
    Write-Host "`n[5/5] التحقق من توفر الرابط العام ($verifyUrl)..." -ForegroundColor Cyan
    $headResponse = Invoke-WebRequest -Uri $verifyUrl -Method Head -UseBasicParsing
    if ($headResponse.StatusCode -ne 200) {
        throw "فشل التحقق من الرابط العام: استجاب بالرمز $($headResponse.StatusCode) بدلاً من 200."
    }
    Write-Host "    [✓] الاستجابة: HTTP $($headResponse.StatusCode) OK" -ForegroundColor Green
}

Write-Host "`n======================================================================" -ForegroundColor Cyan
Write-Host "  [✓] اكتملت عملية إصدار حِصْن v$Version بنجاح!" -ForegroundColor Green
Write-Host "  Package : $PackagePath" -ForegroundColor Gray
Write-Host "  Manifest: $ManifestPath" -ForegroundColor Gray
Write-Host "  URL     : $DownloadUrl" -ForegroundColor Gray
Write-Host "======================================================================`n" -ForegroundColor Cyan
