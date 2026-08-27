using StackExchange.Redis;
using Xunit;
using ZFramework.Cluster;

namespace ZFramework.Redis.Tests;

public sealed class RedisIntegrationTests
{
    [Fact]
    public async Task Pubsub_stream_replay_near_cache_and_generation_CAS_work_together()
    {
        string? configuration = Environment.GetEnvironmentVariable("BLAZORHYPER_REDIS_TEST");
        Assert.SkipUnless(
            !string.IsNullOrWhiteSpace(configuration),
            "Set BLAZORHYPER_REDIS_TEST to a reachable Redis connection string.");
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(configuration!);
        string ns = "test-" + Guid.NewGuid().ToString("n");
        try
        {
            await using var backend = new RedisClusterMapBackend<string, string>(connection, ns, replayRetention: 100);
            await using var first = new ClusterLocalMap<string, string>(backend);
            await using var second = new ClusterLocalMap<string, string>(
                backend,
                NearCacheOptions.Default with { SyncStrategy = NearCacheSyncStrategy.Update });
            await first.SetAsync("key", "v1", TestContext.Current.CancellationToken);
            await WaitUntilAsync(
                async () => (await second.GetAsync("key", TestContext.Current.CancellationToken)).Value == "v1",
                TestContext.Current.CancellationToken);
            second.SimulateDisconnect();
            await first.SetAsync("key", "v2", TestContext.Current.CancellationToken);
            await second.ReconnectAsync(TestContext.Current.CancellationToken);
            Assert.Equal("v2", (await second.GetAsync("key", TestContext.Current.CancellationToken)).Value);

            var store = new RedisGenerationCoordinationStore(connection, ns + "-generation");
            var coordinator = new GenerationCoordinator("test", store);
            GenerationPublishResult published = await coordinator.PublishAsync(
                1,
                "hash",
                [new ReadyNode("a"), new ReadyNode("b")],
                TestContext.Current.CancellationToken);
            Assert.True(published.Committed);
            Assert.Equal(1, (await store.GetActiveAsync(TestContext.Current.CancellationToken))!.Epoch);
            Assert.Contains(
                await store.ReadAsync(0, TestContext.Current.CancellationToken),
                static item => item.Kind == GenerationCoordinationKind.Commit);
        }
        finally
        {
            IDatabase database = connection.GetDatabase();
            RedisKey[] keys =
            [
                $"blazorhyper:{ns}:data", $"blazorhyper:{ns}:version",
                $"blazorhyper:{ns}:sequence", $"blazorhyper:{ns}:epoch", $"blazorhyper:{ns}:events",
                $"blazorhyper:{ns}-generation:active", $"blazorhyper:{ns}-generation:sequence",
                $"blazorhyper:{ns}-generation:events"
            ];
            await database.KeyDeleteAsync(keys);
        }
    }

    private static async Task WaitUntilAsync(
        Func<Task<bool>> predicate,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!await predicate()) await Task.Delay(20, timeout.Token);
    }

    private sealed class ReadyNode(string id) : IGenerationNode
    {
        public string NodeId { get; } = id;
        public ValueTask<bool> StageAsync(GenerationPointer candidate, CancellationToken cancellationToken) =>
            ValueTask.FromResult(true);
        public ValueTask CommitAsync(GenerationPointer candidate, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
        public ValueTask AbortAsync(GenerationPointer candidate, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }
}
