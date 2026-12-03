using System.Runtime.InteropServices;

namespace Hisn.Platform.Windows.Native;

internal static unsafe partial class WinTrustNative
{
    internal static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    internal const uint WtdUiNone = 2;
    internal const uint WtdRevokeNone = 0;
    internal const uint WtdChoiceFile = 1;
    internal const uint WtdChoiceCatalog = 2;
    internal const uint WtdStateActionVerify = 1;
    internal const uint WtdStateActionClose = 2;
    internal const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    internal const int ErrorSuccess = 0;
    internal const int TrustENoSignature = unchecked((int)0x800B0100);
    internal const int TrustEBadDigest = unchecked((int)0x80096010);
    internal const int TrustEExplicitDistrust = unchecked((int)0x800B0111);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WinTrustFileInfo
    {
        public uint CbStruct;
        public char* PcwszFilePath;
        public nint HFile;
        public Guid* PgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WinTrustCatalogInfo
    {
        public uint CbStruct;
        public uint DwCatalogVersion;
        public char* PcwszCatalogFilePath;
        public char* PcwszMemberTag;
        public char* PcwszMemberFilePath;
        public nint HMemberFile;
        public byte* PbCalculatedFileHash;
        public uint CbCalculatedFileHash;
        public nint PcCatalogContext;
        public nint HCatAdmin;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct WinTrustUnion
    {
        [FieldOffset(0)]
        public WinTrustFileInfo* PFile;

        [FieldOffset(0)]
        public WinTrustCatalogInfo* PCatalog;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct WinTrustData
    {
        public uint CbStruct;
        public nint PPolicyCallbackData;
        public nint PSIPClientData;
        public uint DwUIChoice;
        public uint FdwRevocationChecks;
        public uint DwUnionChoice;
        public WinTrustUnion Union;
        public uint DwStateAction;
        public nint HWVTStateData;
        public char* PwszURLReference;
        public uint DwProvFlags;
        public uint DwUIContext;
        public nint PSignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CatalogInfo
    {
        public uint CbStruct;
        public fixed char WszCatalogFile[260];
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CertContext
    {
        public uint DwCertEncodingType;
        public byte* PbCertEncoded;
        public uint CbCertEncoded;
        public nint PCertInfo;
        public nint HCertStore;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CryptProviderCert
    {
        public uint CbStruct;
        public CertContext* PCert;
    }

    [LibraryImport("wintrust.dll", EntryPoint = "WinVerifyTrust")]
    internal static partial int WinVerifyTrust(
        nint hwnd,
        Guid* pgActionID,
        WinTrustData* pWVTData);

    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperProvDataFromStateData")]
    internal static partial nint WTHelperProvDataFromStateData(nint hStateData);

    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperGetProvSignerFromChain")]
    internal static partial nint WTHelperGetProvSignerFromChain(
        nint pProvData,
        uint idxSigner,
        [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner,
        uint idxCounterSigner);

    [LibraryImport("wintrust.dll", EntryPoint = "WTHelperGetProvCertFromChain")]
    internal static partial CryptProviderCert* WTHelperGetProvCertFromChain(
        nint pSgnr,
        uint idxCert);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminAcquireContext2", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptCATAdminAcquireContext2(
        out nint phCatAdmin,
        Guid* pgSubsystem,
        string pwszHashAlgorithm,
        nint pStrongHashPolicy,
        uint dwFlags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminReleaseContext")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptCATAdminReleaseContext(
        nint hCatAdmin,
        uint dwFlags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminCalcHashFromFileHandle2")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptCATAdminCalcHashFromFileHandle2(
        nint hCatAdmin,
        nint hFile,
        ref uint pcbHash,
        byte* pbHash,
        uint dwFlags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminEnumCatalogFromHash")]
    internal static partial nint CryptCATAdminEnumCatalogFromHash(
        nint hCatAdmin,
        byte* pbHash,
        uint cbHash,
        uint dwFlags,
        ref nint phPrevCatInfo);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATAdminReleaseCatalogContext")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptCATAdminReleaseCatalogContext(
        nint hCatAdmin,
        nint hCatInfo,
        uint dwFlags);

    [LibraryImport("wintrust.dll", EntryPoint = "CryptCATCatalogInfoFromContext")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptCATCatalogInfoFromContext(
        nint hCatInfo,
        ref CatalogInfo psCatInfo,
        uint dwFlags);
}
