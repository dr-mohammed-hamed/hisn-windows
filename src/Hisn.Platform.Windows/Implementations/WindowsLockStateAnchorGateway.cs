using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Hisn.Core.Models;
using Hisn.Platform.Windows.Gateways;
using Microsoft.Win32;

namespace Hisn.Platform.Windows.Implementations;

public sealed partial class WindowsLockStateAnchorGateway : ISafeLockStateAnchorGateway
{
    private const string GatewayName = "WindowsLockStateAnchorGateway";
    private const string AnchorSubKeyPath = @"SOFTWARE\Hisn\LockState";
    private const string StateBlobValueName = "StateBlob";
    private const string AnchorPurpose = "HisnLockStateAnchor";

    private const uint CryptProtectUiForbidden = 0x01;
    private const uint CryptProtectLocalMachine = 0x04;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public byte[] ProtectBytes(byte[] plainBytes, string purpose)
    {
        ArgumentNullException.ThrowIfNull(plainBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        if (plainBytes.Length == 0)
        {
            return [];
        }

        var entropy = Encoding.UTF8.GetBytes("Hisn.Windows.Dpapi.v1:" + purpose);
        var dataInHandle = GCHandle.Alloc(plainBytes, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var dataOut = default(DataBlob);

        try
        {
            var dataIn = new DataBlob
            {
                cbData = (uint)plainBytes.Length,
                pbData = dataInHandle.AddrOfPinnedObject()
            };
            var entropyBlob = new DataBlob
            {
                cbData = (uint)entropy.Length,
                pbData = entropyHandle.AddrOfPinnedObject()
            };

            if (!CryptProtectData(
                    ref dataIn,
                    null,
                    ref entropyBlob,
                    nint.Zero,
                    nint.Zero,
                    CryptProtectLocalMachine | CryptProtectUiForbidden,
                    out dataOut))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CryptProtectData failed.");
            }

            var result = new byte[(int)dataOut.cbData];
            Marshal.Copy(dataOut.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (dataOut.pbData != nint.Zero)
            {
                _ = LocalFree(dataOut.pbData);
            }

            if (entropyHandle.IsAllocated)
            {
                entropyHandle.Free();
            }

            if (dataInHandle.IsAllocated)
            {
                dataInHandle.Free();
            }
        }
    }

    public byte[]? UnprotectBytes(byte[] protectedBytes, string purpose)
    {
        ArgumentNullException.ThrowIfNull(protectedBytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        if (protectedBytes.Length == 0)
        {
            return null;
        }

        var entropy = Encoding.UTF8.GetBytes("Hisn.Windows.Dpapi.v1:" + purpose);
        var dataInHandle = GCHandle.Alloc(protectedBytes, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        var dataOut = default(DataBlob);

        try
        {
            var dataIn = new DataBlob
            {
                cbData = (uint)protectedBytes.Length,
                pbData = dataInHandle.AddrOfPinnedObject()
            };
            var entropyBlob = new DataBlob
            {
                cbData = (uint)entropy.Length,
                pbData = entropyHandle.AddrOfPinnedObject()
            };

            if (!CryptUnprotectData(
                    ref dataIn,
                    nint.Zero,
                    ref entropyBlob,
                    nint.Zero,
                    nint.Zero,
                    CryptProtectUiForbidden,
                    out dataOut))
            {
                return null;
            }

            var result = new byte[(int)dataOut.cbData];
            Marshal.Copy(dataOut.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (dataOut.pbData != nint.Zero)
            {
                _ = LocalFree(dataOut.pbData);
            }

            if (entropyHandle.IsAllocated)
            {
                entropyHandle.Free();
            }

            if (dataInHandle.IsAllocated)
            {
                dataInHandle.Free();
            }
        }
    }

    public Task<LockStateAnchorSnapshot?> ReadAnchorAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var key = Registry.LocalMachine.OpenSubKey(AnchorSubKeyPath, writable: false);
        if (key?.GetValue(StateBlobValueName) is not byte[] protectedBytes || protectedBytes.Length == 0)
        {
            return Task.FromResult<LockStateAnchorSnapshot?>(null);
        }

        var plainBytes = UnprotectBytes(protectedBytes, AnchorPurpose);
        if (plainBytes is null || plainBytes.Length == 0)
        {
            throw new CryptographicException("Failed to decrypt protected lock state anchor blob.");
        }

        var json = Encoding.UTF8.GetString(plainBytes);
        var snapshot = JsonSerializer.Deserialize<LockStateAnchorSnapshot>(json, SerializerOptions);
        return Task.FromResult(snapshot);
    }

    public Task<ShieldResult> WriteAnchorAsync(LockStateAnchorSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var json = JsonSerializer.Serialize(snapshot, SerializerOptions);
            var plainBytes = Encoding.UTF8.GetBytes(json);
            var protectedBytes = ProtectBytes(plainBytes, AnchorPurpose);

            using var key = Registry.LocalMachine.CreateSubKey(AnchorSubKeyPath, writable: true)
                ?? throw new InvalidOperationException($"Unable to open or create HKLM\\{AnchorSubKeyPath}.");

            key.SetValue(StateBlobValueName, protectedBytes, RegistryValueKind.Binary);
            ApplyLocalSystemOnlyAcl(key);

            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "LocalSystem or Administrator privileges required to write lock state anchor."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<ShieldResult> EnforceAnchorAclAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                AnchorSubKeyPath,
                RegistryKeyPermissionCheck.ReadWriteSubTree,
                RegistryRights.ChangePermissions | RegistryRights.ReadKey);
            if (key is null)
            {
                return Task.FromResult(ShieldResult.Ok(GatewayName));
            }

            ApplyLocalSystemOnlyAcl(key);
            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "LocalSystem privileges required to enforce lock state anchor ACL."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    public Task<ShieldResult> DeleteAnchorForAuthorizedUninstallAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(
                       AnchorSubKeyPath,
                       RegistryKeyPermissionCheck.ReadWriteSubTree,
                       RegistryRights.ChangePermissions | RegistryRights.ReadKey))
            {
                if (key is not null)
                {
                    var security = key.GetAccessControl();
                    security.SetAccessRuleProtection(isProtected: false, preserveInheritance: true);
                    var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                    security.SetAccessRule(new RegistryAccessRule(
                        adminsSid,
                        RegistryRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));
                    key.SetAccessControl(security);
                }
            }

            Registry.LocalMachine.DeleteSubKeyTree(AnchorSubKeyPath, throwOnMissingSubKey: false);
            return Task.FromResult(ShieldResult.Ok(GatewayName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, "LocalSystem or Administrator privileges required to delete lock state anchor."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(ShieldResult.Fail(GatewayName, ex.Message));
        }
    }

    private static void ApplyLocalSystemOnlyAcl(RegistryKey key)
    {
        var security = new RegistrySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.AddAccessRule(new RegistryAccessRule(
            systemSid,
            RegistryRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        key.SetAccessControl(security);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public uint cbData;
        public nint pbData;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(
        ref DataBlob pDataIn,
        [MarshalAs(UnmanagedType.LPWStr)] string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(
        ref DataBlob pDataIn,
        nint ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint LocalFree(nint hMem);
}
