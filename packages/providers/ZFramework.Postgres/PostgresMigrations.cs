using System.Security.Cryptography;
using System.Text;
using Npgsql;
using ZFramework.Abstractions;

namespace ZFramework.Postgres;

public enum PostgresMigrationRisk
{
    Additive,
    Destructive
}

public sealed record PostgresMigration
{
    public PostgresMigration(
        ContributionId id,
        string sql,
        PostgresMigrationRisk risk = PostgresMigrationRisk.Additive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        Id = id;
        Sql = sql.Replace("\r\n", "\n");
        Risk = risk;
        Checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Sql))).ToLowerInvariant();
    }

    public ContributionId Id { get; }
    public string Sql { get; }
    public PostgresMigrationRisk Risk { get; }
    public string Checksum { get; }
}

public sealed record PostgresMigrationPlan(PluginId PluginId, IReadOnlyList<PostgresMigration> Migrations)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Migrations);
        string[] duplicates = Migrations
            .GroupBy(static migration => migration.Id.Value, StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)
            .ToArray();
        if (duplicates.Length != 0)
        {
            throw new ArgumentException(
                $"Migration IDs are duplicated: {string.Join(", ", duplicates)}",
                nameof(Migrations));
        }
    }
}

public enum PostgresMigrationState
{
    Pending,
    Applied,
    Drifted
}

public sealed record PostgresMigrationStatus(
    PostgresMigration Migration,
    PostgresMigrationState State,
    string? AppliedChecksum);

public sealed record PostgresMigrationResult(
    PluginId PluginId,
    IReadOnlyList<PostgresMigrationStatus> Statuses,
    int AppliedCount);

public static class PostgresMigrationContributions
{
    public static ContributionCatalogId Catalog { get; } = new("z.postgres.migrations");

    public static EffectRegistration AddPostgresMigrationPlan(
        this IPluginContext context,
        PostgresMigrationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        plan.Validate();
        return context.Contributions.Add(
            Catalog,
            new ContributionId(plan.PluginId.Value),
            plan);
    }
}

public sealed class PostgresMigrationRunner(NpgsqlDataSource dataSource)
{
    private const string Ledger = "blazorhyper_plugin_migrations";

    public async ValueTask<PostgresMigrationResult> PlanAsync(
        PostgresMigrationPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        plan.Validate();
        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyDictionary<string, string> applied = await ReadAppliedAsync(
                connection,
                transaction: null,
                plan.PluginId,
                tolerateMissingLedger: true,
                cancellationToken)
            .ConfigureAwait(false);
        return new PostgresMigrationResult(
            plan.PluginId,
            BuildStatuses(plan, applied),
            AppliedCount: 0);
    }

    public async ValueTask<PostgresMigrationResult> ApplyAsync(
        PostgresMigrationPlan plan,
        bool allowDestructive = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        plan.Validate();
        if (!allowDestructive && plan.Migrations.Any(static migration => migration.Risk == PostgresMigrationRisk.Destructive))
        {
            throw new InvalidOperationException(
                "Migration plan contains destructive changes; pass allowDestructive explicitly after review.");
        }

        await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync(cancellationToken)
            .ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            transaction,
            "SELECT pg_advisory_xact_lock(hashtextextended(@scope, 0));",
            command => command.Parameters.AddWithValue("scope", plan.PluginId.Value),
            cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(
            connection,
            transaction,
            $"""
             CREATE TABLE IF NOT EXISTS {Ledger} (
                 plugin_id text NOT NULL,
                 migration_id text NOT NULL,
                 checksum text NOT NULL,
                 applied_at timestamptz NOT NULL DEFAULT now(),
                 PRIMARY KEY (plugin_id, migration_id)
             );
             """,
            configure: null,
            cancellationToken).ConfigureAwait(false);

        IReadOnlyDictionary<string, string> applied = await ReadAppliedAsync(
                connection,
                transaction,
                plan.PluginId,
                tolerateMissingLedger: false,
                cancellationToken)
            .ConfigureAwait(false);
        PostgresMigrationStatus[] statuses = BuildStatuses(plan, applied);
        PostgresMigrationStatus? drift = statuses.FirstOrDefault(
            static status => status.State == PostgresMigrationState.Drifted);
        if (drift is not null)
        {
            throw new InvalidOperationException(
                $"Migration '{drift.Migration.Id}' checksum drifted from '{drift.AppliedChecksum}' to '{drift.Migration.Checksum}'.");
        }

        int appliedCount = 0;
        foreach (PostgresMigrationStatus status in statuses.Where(
                     static status => status.State == PostgresMigrationState.Pending))
        {
            await ExecuteAsync(connection, transaction, status.Migration.Sql, null, cancellationToken)
                .ConfigureAwait(false);
            await ExecuteAsync(
                connection,
                transaction,
                $"INSERT INTO {Ledger} (plugin_id, migration_id, checksum) VALUES (@plugin, @migration, @checksum);",
                command =>
                {
                    command.Parameters.AddWithValue("plugin", plan.PluginId.Value);
                    command.Parameters.AddWithValue("migration", status.Migration.Id.Value);
                    command.Parameters.AddWithValue("checksum", status.Migration.Checksum);
                },
                cancellationToken).ConfigureAwait(false);
            appliedCount++;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PostgresMigrationResult(plan.PluginId, statuses, appliedCount);
    }

    private static PostgresMigrationStatus[] BuildStatuses(
        PostgresMigrationPlan plan,
        IReadOnlyDictionary<string, string> applied) => plan.Migrations
        .Select(migration => applied.TryGetValue(migration.Id.Value, out string? checksum)
            ? new PostgresMigrationStatus(
                migration,
                string.Equals(checksum, migration.Checksum, StringComparison.Ordinal)
                    ? PostgresMigrationState.Applied
                    : PostgresMigrationState.Drifted,
                checksum)
            : new PostgresMigrationStatus(migration, PostgresMigrationState.Pending, null))
        .ToArray();

    private static async ValueTask<IReadOnlyDictionary<string, string>> ReadAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        PluginId pluginId,
        bool tolerateMissingLedger,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var command = new NpgsqlCommand(
                $"SELECT migration_id, checksum FROM {Ledger} WHERE plugin_id = @plugin;",
                connection,
                transaction);
            command.Parameters.AddWithValue("plugin", pluginId.Value);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result.Add(reader.GetString(0), reader.GetString(1));
            }
            return result;
        }
        catch (PostgresException exception) when (tolerateMissingLedger && exception.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return new Dictionary<string, string>();
        }
    }

    private static async ValueTask ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        Action<NpgsqlCommand>? configure,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        configure?.Invoke(command);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
