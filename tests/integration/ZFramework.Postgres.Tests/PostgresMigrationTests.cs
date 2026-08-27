using Npgsql;
using Xunit;
using ZFramework.Abstractions;

namespace ZFramework.Postgres.Tests;

public sealed class PostgresMigrationTests
{
    [Fact]
    public async Task Migration_model_is_deterministic_and_destructive_changes_require_explicit_authority()
    {
        var first = new PostgresMigration(
            new ContributionId("drop.legacy"),
            "DROP TABLE legacy;",
            PostgresMigrationRisk.Destructive);
        var second = new PostgresMigration(
            new ContributionId("drop.legacy"),
            "DROP TABLE legacy;",
            PostgresMigrationRisk.Destructive);
        Assert.Equal(first.Checksum, second.Checksum);
        Assert.Throws<ArgumentException>(() => new PostgresMigrationPlan(
            new PluginId("z.test.duplicates"),
            [first, second]).Validate());

        await using NpgsqlDataSource unreachable = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=1");
        var runner = new PostgresMigrationRunner(unreachable);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ApplyAsync(
                new PostgresMigrationPlan(new PluginId("z.test.guard"), [first]),
                allowDestructive: false,
                TestContext.Current.CancellationToken)
            .AsTask());
    }

    [Fact]
    public async Task Checksummed_plan_applies_once_and_detects_drift()
    {
        string? connectionString = Environment.GetEnvironmentVariable("BLAZORHYPER_POSTGRES_TEST");
        Assert.SkipUnless(
            !string.IsNullOrWhiteSpace(connectionString),
            "Set BLAZORHYPER_POSTGRES_TEST to a disposable PostgreSQL database.");
        await using NpgsqlDataSource dataSource = NpgsqlDataSource.Create(connectionString!);
        string suffix = Guid.NewGuid().ToString("n");
        var pluginId = new PluginId("z.test.pg." + suffix);
        string table = "bh_test_" + suffix;
        var migration = new PostgresMigration(
            new ContributionId("create.customers"),
            $"CREATE TABLE {table} (id bigint PRIMARY KEY, name text NOT NULL);");
        var runner = new PostgresMigrationRunner(dataSource);
        try
        {
            Task<PostgresMigrationResult> firstApply = runner.ApplyAsync(
                new PostgresMigrationPlan(pluginId, [migration]),
                cancellationToken: TestContext.Current.CancellationToken).AsTask();
            Task<PostgresMigrationResult> secondApply = runner.ApplyAsync(
                new PostgresMigrationPlan(pluginId, [migration]),
                cancellationToken: TestContext.Current.CancellationToken).AsTask();
            PostgresMigrationResult[] concurrent = await Task.WhenAll(firstApply, secondApply);
            Assert.Equal(1, concurrent.Sum(static result => result.AppliedCount));
            PostgresMigrationResult repeated = await runner.ApplyAsync(
                new PostgresMigrationPlan(pluginId, [migration]),
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, repeated.AppliedCount);

            var drifted = new PostgresMigration(
                migration.Id,
                $"CREATE TABLE {table} (id bigint PRIMARY KEY, display_name text NOT NULL);");
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ApplyAsync(
                    new PostgresMigrationPlan(pluginId, [drifted]),
                    cancellationToken: TestContext.Current.CancellationToken)
                .AsTask());
        }
        finally
        {
            await using NpgsqlCommand cleanup = dataSource.CreateCommand(
                $"DROP TABLE IF EXISTS {table}; DELETE FROM blazorhyper_plugin_migrations WHERE plugin_id = @plugin;");
            cleanup.Parameters.AddWithValue("plugin", pluginId.Value);
            await cleanup.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }
}
