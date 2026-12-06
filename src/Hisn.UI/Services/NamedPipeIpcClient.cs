using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Hisn.Core.Models;
using Hisn.Ipc.Constants;
using Hisn.Ipc.Contracts;
using Hisn.Ipc.Dtos;

namespace Hisn.UI.Services;

public sealed class NamedPipeIpcClient : IIpcClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly TimeSpan IpcRequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ManagedAppsRequestTimeout = TimeSpan.FromSeconds(45);

    private readonly string _pipeName;
    private volatile bool _disposed;

    public NamedPipeIpcClient(string? pipeName = null)
    {
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? IpcConstants.PipeName : pipeName;
    }

    public async Task<bool> PingServiceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<PingRequest, bool?>(
                IpcConstants.CommandPing,
                new PingRequest(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true, Data: true };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public async Task<ProtectionSnapshotDto?> GetProtectionSnapshotAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<GetSnapshotRequest, ProtectionSnapshotDto>(
                IpcConstants.CommandGetSnapshot,
                new GetSnapshotRequest(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<ShieldResult>> RequestPolicyUpdateAsync(
        DevicePolicyBundle policy,
        ProtectionTransitionToken? token = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        try
        {
            var response = await SendRequestAsync<UpdatePolicyRequest, IReadOnlyList<ShieldResult>>(
                IpcConstants.CommandUpdatePolicy,
                new UpdatePolicyRequest(policy, token),
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: not null })
            {
                return response.Data;
            }

            return [ShieldResult.Fail("NamedPipeIpcClient", response?.ErrorMessage ?? "Policy update request failed.")];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return [ShieldResult.Fail("NamedPipeIpcClient", ex.Message)];
        }
    }

    public async Task<IReadOnlyList<ShieldResult>> RequestEmergencyRollbackAsync(
        string reason,
        ProtectionTransitionToken? transitionToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        try
        {
            var response = await SendRequestAsync<TriggerEmergencyRollbackRequest, IReadOnlyList<ShieldResult>>(
                IpcConstants.CommandEmergencyRollback,
                new TriggerEmergencyRollbackRequest(reason, transitionToken),
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: not null })
            {
                return response.Data;
            }

            return [ShieldResult.Fail("NamedPipeIpcClient", response?.ErrorMessage ?? "Emergency rollback request failed.")];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return [ShieldResult.Fail("NamedPipeIpcClient", ex.Message)];
        }
    }

    public async Task<GuardianStatusDto?> GetGuardianStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<GetGuardianStatusRequest, GuardianStatusDto>(
                IpcConstants.CommandGetGuardianStatus,
                new GetGuardianStatusRequest(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<SetGuardianLockResultDto> SetGuardianLockAsync(
        string? newPin,
        int cooldownMinutes,
        string? currentPin,
        ProtectionTransitionToken? transitionToken = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<SetGuardianLockRequest, SetGuardianLockResultDto>(
                IpcConstants.CommandSetGuardianLock,
                new SetGuardianLockRequest(newPin, cooldownMinutes, currentPin, transitionToken),
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: { } result })
            {
                return result;
            }

            return new SetGuardianLockResultDto(
                false,
                "Rejected",
                response?.ErrorMessage ?? "Guardian lock update failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SetGuardianLockResultDto(false, "ServiceOffline", ex.Message);
        }
    }

    public async Task<SetGuardianLockResultDto> EnableSelfControlLockAsync(
        SelfControlLockMode mode,
        string? keyFileContent,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<EnableSelfControlLockRequest, SetGuardianLockResultDto>(
                IpcConstants.CommandEnableSelfControlLock,
                new EnableSelfControlLockRequest(mode, keyFileContent),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true, Data: { } result }
                ? result
                : new SetGuardianLockResultDto(false, "Rejected", response?.ErrorMessage ?? "Enable Self-Control Lock failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SetGuardianLockResultDto(false, "ServiceOffline", ex.Message);
        }
    }

    public async Task<SetGuardianLockResultDto> DisableOrRotateSelfControlLockAsync(
        string? currentKeyFileContent,
        SelfControlLockMode nextMode,
        string? nextKeyFileContent,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<DisableOrRotateSelfControlLockRequest, SetGuardianLockResultDto>(
                IpcConstants.CommandDisableOrRotateSelfControlLock,
                new DisableOrRotateSelfControlLockRequest(currentKeyFileContent, nextMode, nextKeyFileContent),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true, Data: { } result }
                ? result
                : new SetGuardianLockResultDto(false, "Rejected", response?.ErrorMessage ?? "Update Self-Control Lock failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SetGuardianLockResultDto(false, "ServiceOffline", ex.Message);
        }
    }

    public async Task<SetGuardianLockResultDto> RequestEmergencyResetAsync(
        string reason,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<RequestEmergencyResetRequest, SetGuardianLockResultDto>(
                IpcConstants.CommandRequestEmergencyReset,
                new RequestEmergencyResetRequest(reason),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true, Data: { } result }
                ? result
                : new SetGuardianLockResultDto(false, "Rejected", response?.ErrorMessage ?? "Emergency reset request failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SetGuardianLockResultDto(false, "ServiceOffline", ex.Message);
        }
    }

    public async Task<SetGuardianLockResultDto> CancelEmergencyResetAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<CancelEmergencyResetRequest, SetGuardianLockResultDto>(
                IpcConstants.CommandCancelEmergencyReset,
                new CancelEmergencyResetRequest(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true, Data: { } result }
                ? result
                : new SetGuardianLockResultDto(false, "Rejected", response?.ErrorMessage ?? "Cancel emergency reset failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SetGuardianLockResultDto(false, "ServiceOffline", ex.Message);
        }
    }

    public async Task<SetGuardianLockResultDto> CompleteEmergencyResetAsync(
        SelfControlLockMode nextMode,
        string? newKeyFileContent,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<CompleteEmergencyResetRequest, SetGuardianLockResultDto>(
                IpcConstants.CommandCompleteEmergencyReset,
                new CompleteEmergencyResetRequest(nextMode, newKeyFileContent),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true, Data: { } result }
                ? result
                : new SetGuardianLockResultDto(false, "Rejected", response?.ErrorMessage ?? "Complete emergency reset failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SetGuardianLockResultDto(false, "ServiceOffline", ex.Message);
        }
    }

    public async Task<UnlockTokenResultDto> RequestUnlockTokenAsync(
        string? pin,
        string reason,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<RequestUnlockTokenRequest, UnlockTokenResultDto>(
                IpcConstants.CommandRequestUnlockToken,
                new RequestUnlockTokenRequest(pin, reason),
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: not null })
            {
                return response.Data;
            }

            return new UnlockTokenResultDto(
                false,
                "Error",
                response?.ErrorMessage ?? "Unlock token request failed.",
                null,
                0);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UnlockTokenResultDto(false, "ServiceOffline", ex.Message, null, 0);
        }
    }

    public async Task<DiagnosticsExportResultDto> ExportDiagnosticsAsync(
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<ExportDiagnosticsRequest, DiagnosticsExportResultDto>(
                IpcConstants.CommandExportDiagnostics,
                new ExportDiagnosticsRequest(outputDirectory),
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: not null })
            {
                return response.Data;
            }

            return new DiagnosticsExportResultDto(false, null, response?.ErrorMessage ?? "Diagnostics export failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DiagnosticsExportResultDto(false, null, ex.Message);
        }
    }

    public Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(CancellationToken cancellationToken = default)
        => GetManagedAppsAsync(forceRefresh: false, cancellationToken);

    public async Task<GetManagedAppsResponseDto?> GetManagedAppsAsync(
        bool forceRefresh,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<GetManagedAppsRequest, GetManagedAppsResponseDto>(
                IpcConstants.CommandGetManagedApps,
                new GetManagedAppsRequest(forceRefresh),
                cancellationToken,
                ManagedAppsRequestTimeout).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<InspectAppFileResponseDto> InspectAppFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<InspectAppFileRequest, InspectAppFileResponseDto>(
                IpcConstants.CommandInspectAppFile,
                new InspectAppFileRequest(filePath),
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: not null })
            {
                return response.Data;
            }

            return new InspectAppFileResponseDto(false, null, response?.ErrorMessage ?? "App file inspection failed.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new InspectAppFileResponseDto(false, null, ex.Message);
        }
    }

    public async Task<GetAppIconResponseDto?> GetAppIconAsync(
        string normalizedPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedPath))
        {
            return null;
        }

        try
        {
            var response = await SendRequestAsync<GetAppIconRequest, GetAppIconResponseDto>(
                IpcConstants.CommandGetAppIcon,
                new GetAppIconRequest(normalizedPath),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<UninstallStatusDto?> GetUninstallStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<GetUninstallStatusRequest, UninstallStatusDto>(
                IpcConstants.CommandGetUninstallStatus,
                new GetUninstallStatusRequest(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public Task<UninstallStatusDto?> RequestUninstallAsync(
        string reason,
        CancellationToken cancellationToken = default) =>
        RequestUninstallAsync(reason, pin: null, cancellationToken);

    public async Task<UninstallStatusDto?> RequestUninstallAsync(
        string reason,
        string? pin,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<RequestUninstallRequest, UninstallStatusDto>(
                IpcConstants.CommandRequestUninstall,
                new RequestUninstallRequest(string.IsNullOrWhiteSpace(reason) ? "User requested uninstall" : reason.Trim(), pin),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<UninstallStatusDto?> CancelUninstallAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<CancelUninstallRequest, UninstallStatusDto>(
                IpcConstants.CommandCancelUninstall,
                new CancelUninstallRequest(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<UpdateStatusDto?> GetUpdateStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<object, UpdateStatusDto>(
                IpcConstants.CommandGetUpdateStatus,
                new object(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<UpdateStatusDto?> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<object, UpdateStatusDto>(
                IpcConstants.CommandCheckForUpdates,
                new object(),
                cancellationToken).ConfigureAwait(false);

            return response is { Success: true } ? response.Data : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<UpdateActionResultDto?> ApplyLocalUpdateAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);

        try
        {
            var response = await SendRequestAsync<ApplyLocalUpdateRequestDto, UpdateActionResultDto>(
                IpcConstants.CommandApplyLocalUpdate,
                new ApplyLocalUpdateRequestDto(packagePath),
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: not null })
            {
                return response.Data;
            }

            return new UpdateActionResultDto(
                false,
                response?.ErrorMessage ?? "Failed to apply update.",
                null,
                false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateActionResultDto(false, ex.Message, null, false);
        }
    }

    public async Task<UpdateActionResultDto?> DownloadAndApplyUpdateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await SendRequestAsync<object?, UpdateActionResultDto>(
                IpcConstants.CommandDownloadAndApplyUpdate,
                null,
                cancellationToken).ConfigureAwait(false);

            if (response is { Success: true, Data: not null })
            {
                return response.Data;
            }

            return new UpdateActionResultDto(
                false,
                response?.ErrorMessage ?? "Failed to download and apply update.",
                null,
                false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateActionResultDto(false, ex.Message, null, false);
        }
    }

    private async Task<IpcResponse<TResponse>?> SendRequestAsync<TRequest, TResponse>(
        string commandName,
        TRequest payload,
        CancellationToken cancellationToken,
        TimeSpan? timeoutOverride = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var pipeClient = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        await using (pipeClient.ConfigureAwait(false))
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(IpcConstants.ConnectTimeoutMilliseconds);

            await pipeClient.ConnectAsync(connectCts.Token).ConfigureAwait(false);

            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ioCts.CancelAfter(timeoutOverride ?? IpcRequestTimeout);

            using var reader = new StreamReader(pipeClient, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var writer = new StreamWriter(pipeClient, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
            await using (writer.ConfigureAwait(false))
            {
                var envelope = IpcEnvelope.Create(commandName, payload);
                var json = JsonSerializer.Serialize(envelope, JsonOptions);

                await writer.WriteLineAsync(json.AsMemory(), ioCts.Token).ConfigureAwait(false);

                var responseLine = await reader.ReadLineAsync(ioCts.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(responseLine))
                {
                    return null;
                }

                responseLine = responseLine.TrimStart('\uFEFF');

                return JsonSerializer.Deserialize<IpcResponse<TResponse>>(responseLine, JsonOptions);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return ValueTask.CompletedTask;
    }
}
