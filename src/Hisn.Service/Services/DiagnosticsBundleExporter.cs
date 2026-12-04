using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Hisn.Core.Engine;
using Hisn.Data.Repositories;
using Hisn.Ipc.Dtos;
using Hisn.Platform.Windows.Gateways;
using Hisn.Service.Dns;

namespace Hisn.Service.Services;

public sealed class DiagnosticsBundleExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly ProtectionEngine _protectionEngine;
    private readonly IDiagnosticRepository _diagnosticRepository;
    private readonly IOsEnvironmentAuditor _environmentAuditor;
    private readonly LocalDnsProxyServer _localDnsProxy;

    public DiagnosticsBundleExporter(
        ProtectionEngine protectionEngine,
        IDiagnosticRepository diagnosticRepository,
        IOsEnvironmentAuditor environmentAuditor,
        LocalDnsProxyServer localDnsProxy)
    {
        _protectionEngine = protectionEngine ?? throw new ArgumentNullException(nameof(protectionEngine));
        _diagnosticRepository = diagnosticRepository ?? throw new ArgumentNullException(nameof(diagnosticRepository));
        _environmentAuditor = environmentAuditor ?? throw new ArgumentNullException(nameof(environmentAuditor));
        _localDnsProxy = localDnsProxy ?? throw new ArgumentNullException(nameof(localDnsProxy));
    }

    public async Task<DiagnosticsExportResultDto> ExportAsync(string outputDirectory, CancellationToken ct = default)
    {
        try
        {
            if (!TryResolveSafeOutputDirectory(outputDirectory, out var targetDir, out var validationError))
            {
                return new DiagnosticsExportResultDto(false, null, validationError);
            }

            if (HasAnyReparsePointInHierarchy(targetDir))
            {
                return new DiagnosticsExportResultDto(false, null, "Export directory or an ancestor path cannot be a symlink or junction.");
            }

            if (!Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            if (HasAnyReparsePointInHierarchy(targetDir))
            {
                return new DiagnosticsExportResultDto(false, null, "Export directory or an ancestor path cannot be a symlink or junction.");
            }

            var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var zipPath = Path.Combine(targetDir, $"Hisn-Diagnostics-{timestamp}-{Guid.NewGuid().ToString("N")[..6]}.zip");

            var statuses = await _protectionEngine.GetShieldStatusesAsync(ct).ConfigureAwait(false);
            var policy = _protectionEngine.CurrentPolicy;
            var isProtected = HisnServiceMetadata.IsOverallProtected(policy, statuses);

            var snapshot = new ProtectionSnapshotDto(
                IsOverallProtected: isProtected,
                DnsMode: policy.DnsProtectionMode,
                ActiveProvider: policy.FamilyDnsProvider,
                ShieldStatuses: statuses,
                ActivePolicy: policy,
                SnapshotTimeUtc: DateTimeOffset.UtcNow,
                ServiceVersion: HisnServiceMetadata.ServiceVersion,
                TotalDnsQueries: _localDnsProxy.TotalQueriesCount,
                BlockedDnsQueries: _localDnsProxy.BlockedQueriesCount,
                IsLocalDnsActive: _localDnsProxy.IsRunning);

            var envReport = _environmentAuditor.AuditEnvironment();
            var recentEvents = await _diagnosticRepository.GetRecentEventsAsync(100, ct).ConfigureAwait(false);

            var zipStream = new FileStream(zipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            await using (zipStream.ConfigureAwait(false))
            {
                using var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false);

                await WriteJsonEntryAsync(archive, "snapshot.json", new { Snapshot = snapshot, Environment = envReport }, ct).ConfigureAwait(false);
                await WriteJsonEntryAsync(archive, "recent-events.json", recentEvents, ct).ConfigureAwait(false);

                var logsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Hisn", "logs");
                if (Directory.Exists(logsDir))
                {
                    var logFiles = Directory.EnumerateFiles(logsDir, "service-*.log")
                        .Concat(Directory.EnumerateFiles(logsDir, "watchdog-*.log"))
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .Take(6);

                    foreach (var logPath in logFiles)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var entry = archive.CreateEntry($"logs/{Path.GetFileName(logPath)}", CompressionLevel.Optimal);
                            var entryStream = entry.Open();
                            await using (entryStream.ConfigureAwait(false))
                            {
                                var sourceStream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                                await using (sourceStream.ConfigureAwait(false))
                                {
                                    await sourceStream.CopyToAsync(entryStream, ct).ConfigureAwait(false);
                                }
                            }
                        }
                        catch
                        {
                            // Skip inaccessible log file without failing the bundle export
                        }
                    }
                }
            }

            return new DiagnosticsExportResultDto(true, zipPath, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DiagnosticsExportResultDto(false, null, ex.Message);
        }
    }

    internal static bool HasAnyReparsePointInHierarchy(string path)
    {
        var current = new DirectoryInfo(path);
        while (current is not null)
        {
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }

            current = current.Parent;
        }

        return false;
    }

    public static bool TryResolveSafeOutputDirectory(string? outputDirectory, out string resolvedDir, out string? error)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            var commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (string.IsNullOrWhiteSpace(commonData))
            {
                commonData = @"C:\ProgramData";
            }

            resolvedDir = Path.Combine(commonData, "Hisn", "exports");
            error = null;
            return true;
        }

        var trimmed = outputDirectory.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            !Path.IsPathFullyQualified(trimmed))
        {
            resolvedDir = string.Empty;
            error = "Export directory must be a local absolute path without UNC or traversal segments.";
            return false;
        }

        var fullPath = Path.GetFullPath(trimmed);
        if (Uri.TryCreate(fullPath, UriKind.Absolute, out var uri) && uri.IsUnc)
        {
            resolvedDir = string.Empty;
            error = "UNC paths are not permitted for diagnostics export.";
            return false;
        }

        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var protectedDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Hisn",
            "data");

        string[] blockedRoots = [windowsDir, programFiles, programFilesX86, protectedDataDir];
        foreach (var blocked in blockedRoots)
        {
            if (!string.IsNullOrWhiteSpace(blocked) &&
                (fullPath.Equals(blocked, StringComparison.OrdinalIgnoreCase) ||
                 fullPath.StartsWith(blocked.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                resolvedDir = string.Empty;
                error = "Exporting diagnostics into protected OS or internal Hisn data directories is not permitted.";
                return false;
            }
        }

        resolvedDir = fullPath;
        error = null;
        return true;
    }

    private static async Task WriteJsonEntryAsync<T>(ZipArchive archive, string entryName, T payload, CancellationToken ct)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        var stream = entry.Open();
        await using (stream.ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(stream, payload, JsonOptions, ct).ConfigureAwait(false);
        }
    }
}
