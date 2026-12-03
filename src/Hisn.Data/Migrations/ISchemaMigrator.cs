namespace Hisn.Data.Migrations;

public interface ISchemaMigrator
{
    int TargetVersion { get; }

    Task<int> GetCurrentVersionAsync(CancellationToken cancellationToken = default);

    Task MigrateAsync(CancellationToken cancellationToken = default);
}
