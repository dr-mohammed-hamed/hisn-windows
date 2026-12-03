using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Data;
using Hisn.Platform.Windows.Gateways;
using Hisn.Platform.Windows.Native;

namespace Hisn.Platform.Windows.Implementations;

public sealed class WindowsAppSignatureVerifier : ISafeAppSignatureVerifier
{
    private const int MaxCacheEntries = 2048;

    private readonly record struct SignatureCacheKey(
        string NormalizedUpperPath,
        long LastWriteTimeUtcTicks,
        long FileLength);

    private readonly ConcurrentDictionary<SignatureCacheKey, AppSignatureInfo> _cache = new();

    public AppSignatureInfo VerifyExecutable(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return new AppSignatureInfo(AppSignatureStatus.NotChecked, null, null, "File path is empty.");
        }

        var normalizedPath = AppFirewallDefaults.ExpandAndNormalizePath(filePath);
        if (string.IsNullOrEmpty(normalizedPath) || !File.Exists(normalizedPath))
        {
            return new AppSignatureInfo(AppSignatureStatus.NotChecked, null, null, "File does not exist.");
        }

        SignatureCacheKey cacheKey;
        try
        {
            var info = new FileInfo(normalizedPath);
            cacheKey = new SignatureCacheKey(
                normalizedPath.ToUpperInvariant(),
                info.LastWriteTimeUtc.Ticks,
                info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new AppSignatureInfo(AppSignatureStatus.NotChecked, null, null, ex.Message);
        }

        if (_cache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var verified = VerifyUncached(normalizedPath);
        if (_cache.Count >= MaxCacheEntries)
        {
            _cache.Clear();
        }
        _cache.TryAdd(cacheKey, verified);
        return verified;
    }

    private static unsafe AppSignatureInfo VerifyUncached(string normalizedPath)
    {
        var actionId = WinTrustNative.ActionGenericVerifyV2;

        fixed (char* pFilePath = normalizedPath)
        {
            var fileInfo = new WinTrustNative.WinTrustFileInfo
            {
                CbStruct = (uint)Marshal.SizeOf<WinTrustNative.WinTrustFileInfo>(),
                PcwszFilePath = pFilePath,
                HFile = 0,
                PgKnownSubject = null
            };

            var trustData = new WinTrustNative.WinTrustData
            {
                CbStruct = (uint)Marshal.SizeOf<WinTrustNative.WinTrustData>(),
                PPolicyCallbackData = 0,
                PSIPClientData = 0,
                DwUIChoice = WinTrustNative.WtdUiNone,
                FdwRevocationChecks = WinTrustNative.WtdRevokeNone,
                DwUnionChoice = WinTrustNative.WtdChoiceFile,
                Union = new WinTrustNative.WinTrustUnion { PFile = &fileInfo },
                DwStateAction = WinTrustNative.WtdStateActionVerify,
                HWVTStateData = 0,
                PwszURLReference = null,
                DwProvFlags = WinTrustNative.WtdCacheOnlyUrlRetrieval,
                DwUIContext = 0,
                PSignatureSettings = 0
            };

            try
            {
                var status = WinTrustNative.WinVerifyTrust(0, &actionId, &trustData);

                if (status == WinTrustNative.ErrorSuccess)
                {
                    var (publisherName, thumbprint) = ExtractSignerDetails(trustData.HWVTStateData);
                    return new AppSignatureInfo(
                        AppSignatureStatus.ValidSigned,
                        publisherName,
                        thumbprint,
                        null);
                }

                if (status == WinTrustNative.TrustENoSignature)
                {
                    return VerifyCatalogSignature(normalizedPath);
                }

                return new AppSignatureInfo(
                    AppSignatureStatus.InvalidOrTampered,
                    null,
                    null,
                    $"WinVerifyTrust failed with HRESULT 0x{status:X8}.");
            }
            finally
            {
                if (trustData.HWVTStateData != 0)
                {
                    trustData.DwStateAction = WinTrustNative.WtdStateActionClose;
                    _ = WinTrustNative.WinVerifyTrust(0, &actionId, &trustData);
                }
            }
        }
    }

    private static unsafe AppSignatureInfo VerifyCatalogSignature(string normalizedPath)
    {
        if (!WinTrustNative.CryptCATAdminAcquireContext2(out var hCatAdmin, null, "SHA256", 0, 0)
            || hCatAdmin == 0)
        {
            return new AppSignatureInfo(
                AppSignatureStatus.Unsigned,
                null,
                null,
                "Executable has no Authenticode signature.");
        }

        nint hCatInfo = 0;
        try
        {
            using var fileHandle = File.OpenHandle(
                normalizedPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            var addRef = false;
            try
            {
                fileHandle.DangerousAddRef(ref addRef);
                var rawFileHandle = fileHandle.DangerousGetHandle();

                Span<byte> hashBuffer = stackalloc byte[64];
                uint hashLength = (uint)hashBuffer.Length;

                fixed (byte* pHash = hashBuffer)
                {
                    if (!WinTrustNative.CryptCATAdminCalcHashFromFileHandle2(
                        hCatAdmin,
                        rawFileHandle,
                        ref hashLength,
                        pHash,
                        0) || hashLength == 0)
                    {
                        return new AppSignatureInfo(
                            AppSignatureStatus.Unsigned,
                            null,
                            null,
                            "Executable has no Authenticode signature.");
                    }

                    nint prevCatInfo = 0;
                    hCatInfo = WinTrustNative.CryptCATAdminEnumCatalogFromHash(
                        hCatAdmin,
                        pHash,
                        hashLength,
                        0,
                        ref prevCatInfo);

                    if (hCatInfo == 0)
                    {
                        return new AppSignatureInfo(
                            AppSignatureStatus.Unsigned,
                            null,
                            null,
                            "Executable has no Authenticode signature.");
                    }

                    var catInfo = new WinTrustNative.CatalogInfo
                    {
                        CbStruct = (uint)Marshal.SizeOf<WinTrustNative.CatalogInfo>()
                    };

                    if (!WinTrustNative.CryptCATCatalogInfoFromContext(hCatInfo, ref catInfo, 0))
                    {
                        return new AppSignatureInfo(
                            AppSignatureStatus.Unsigned,
                            null,
                            null,
                            "Executable has no Authenticode signature.");
                    }

                    var memberTag = Convert.ToHexString(hashBuffer[..(int)hashLength]);
                    var actionId = WinTrustNative.ActionGenericVerifyV2;

                    fixed (char* pMemberTag = memberTag)
                    fixed (char* pFilePath = normalizedPath)
                    {
                        var wvtCatalogInfo = new WinTrustNative.WinTrustCatalogInfo
                        {
                            CbStruct = (uint)Marshal.SizeOf<WinTrustNative.WinTrustCatalogInfo>(),
                            DwCatalogVersion = 0,
                            PcwszCatalogFilePath = catInfo.WszCatalogFile,
                            PcwszMemberTag = pMemberTag,
                            PcwszMemberFilePath = pFilePath,
                            HMemberFile = rawFileHandle,
                            PbCalculatedFileHash = pHash,
                            CbCalculatedFileHash = hashLength,
                            PcCatalogContext = 0,
                            HCatAdmin = hCatAdmin
                        };

                        var trustData = new WinTrustNative.WinTrustData
                        {
                            CbStruct = (uint)Marshal.SizeOf<WinTrustNative.WinTrustData>(),
                            PPolicyCallbackData = 0,
                            PSIPClientData = 0,
                            DwUIChoice = WinTrustNative.WtdUiNone,
                            FdwRevocationChecks = WinTrustNative.WtdRevokeNone,
                            DwUnionChoice = WinTrustNative.WtdChoiceCatalog,
                            Union = new WinTrustNative.WinTrustUnion { PCatalog = &wvtCatalogInfo },
                            DwStateAction = WinTrustNative.WtdStateActionVerify,
                            HWVTStateData = 0,
                            PwszURLReference = null,
                            DwProvFlags = WinTrustNative.WtdCacheOnlyUrlRetrieval,
                            DwUIContext = 0,
                            PSignatureSettings = 0
                        };

                        try
                        {
                            var status = WinTrustNative.WinVerifyTrust(0, &actionId, &trustData);
                            if (status == WinTrustNative.ErrorSuccess)
                            {
                                var (publisherName, thumbprint) = ExtractSignerDetails(trustData.HWVTStateData);
                                return new AppSignatureInfo(
                                    AppSignatureStatus.ValidSigned,
                                    publisherName,
                                    thumbprint,
                                    null);
                            }

                            if (status == WinTrustNative.TrustENoSignature)
                            {
                                return new AppSignatureInfo(
                                    AppSignatureStatus.Unsigned,
                                    null,
                                    null,
                                    "Executable has no Authenticode signature.");
                            }

                            return new AppSignatureInfo(
                                AppSignatureStatus.InvalidOrTampered,
                                null,
                                null,
                                $"Catalog WinVerifyTrust failed with HRESULT 0x{status:X8}.");
                        }
                        finally
                        {
                            if (trustData.HWVTStateData != 0)
                            {
                                trustData.DwStateAction = WinTrustNative.WtdStateActionClose;
                                _ = WinTrustNative.WinVerifyTrust(0, &actionId, &trustData);
                            }
                        }
                    }
                }
            }
            finally
            {
                if (addRef)
                {
                    fileHandle.DangerousRelease();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new AppSignatureInfo(AppSignatureStatus.NotChecked, null, null, ex.Message);
        }
        finally
        {
            if (hCatInfo != 0)
            {
                _ = WinTrustNative.CryptCATAdminReleaseCatalogContext(hCatAdmin, hCatInfo, 0);
            }

            _ = WinTrustNative.CryptCATAdminReleaseContext(hCatAdmin, 0);
        }
    }

    private static unsafe (string? PublisherName, string? Thumbprint) ExtractSignerDetails(nint stateData)
    {
        if (stateData == 0)
        {
            return (null, null);
        }

        var provData = WinTrustNative.WTHelperProvDataFromStateData(stateData);
        if (provData == 0)
        {
            return (null, null);
        }

        var signer = WinTrustNative.WTHelperGetProvSignerFromChain(provData, 0, false, 0);
        if (signer == 0)
        {
            return (null, null);
        }

        var provCert = WinTrustNative.WTHelperGetProvCertFromChain(signer, 0);
        if (provCert == null || provCert->PCert == null)
        {
            return (null, null);
        }

        var certContext = provCert->PCert;
        if (certContext->PbCertEncoded == null || certContext->CbCertEncoded == 0)
        {
            return (null, null);
        }

        var certBytes = new ReadOnlySpan<byte>(certContext->PbCertEncoded, (int)certContext->CbCertEncoded);
        using var cert = X509CertificateLoader.LoadCertificate(certBytes);
        var simpleName = cert.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        var publisher = string.IsNullOrWhiteSpace(simpleName) ? cert.Subject : simpleName;
        var thumbprint = string.IsNullOrWhiteSpace(cert.Thumbprint) ? null : cert.Thumbprint;

        return (publisher, thumbprint);
    }
}
