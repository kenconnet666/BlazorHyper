using StackExchange.Redis;
using Xunit;
using ZFramework.Cluster;

namespace ZFramework.Redis.Tests;

public sealed class RedisIntegrationTests
{
    [Fact]
    public async Task Concurrent_coordinators_are_fenced_to_one_committed_generation()
    {
        string? configuration = Environment.GetEnvironmentVariable("BLAZORHYPER_REDIS_TEST");
        Assert.SkipUnless(
            !string.IsNullOrWhiteSpace(configuration),
            "Set BLAZORHYPER_REDIS_TEST to a reachable Redis connection string.");
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(configuration!);
        string ns = "test-fencing-" + Guid.NewGuid().ToString("n");
        var store = new RedisGenerationCoordinationStore(connection, ns);
        using var barrier = new Barrier(2);
        var first = new GenerationCoordinator("first", store);
        var second = new GenerationCoordinator("second", store);
        try
        {
            Task<GenerationPublishResult> firstPublish = first.PublishAsync(
                1,
                "hash-first",
                [new SynchronizingNode("node-first", barrier)],
                TestContext.Current.CancellationToken).AsTask();
            Task<GenerationPublishResult> secondPublish = second.PublishAsync(
                1,
                "hash-second",
                [new SynchronizingNode("node-second", barrier)],
                TestContext.Current.CancellationToken).AsTask();
            GenerationPublishResult[] results = await Task.WhenAll(firstPublish, secondPublish);

            Assert.Single(results, static result => result.Committed);
            Assert.Single(results, static result => !result.Committed && result.FailureNode == "fencing-cas");
            GenerationPointer active = (await store.GetActiveAsync(
                TestContext.Current.CancellationToken))!;
            Assert.Contains(active.ContentHash, new[] { "hash-first", "hash-second" });
            Assert.Contains(
                await store.ReadAsync(0, TestContext.Current.CancellationToken),
                static item => item.Kind == GenerationCoordinationKind.Abort &&
                               item.Reason == "fencing CAS failed");
        }
        finally
        {
            IDatabase database = connection.GetDatabase();
            await database.KeyDeleteAsync(
            [
                $"blazorhyper:{ns}:active",
                $"blazorhyper:{ns}:sequence",
                $"blazorhyper:{ns}:events"
            ]);
        }
    }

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
            await first.SetAsync("key", "v3", TestContext.Current.CancellationToken);
            await first.SetAsync("key", "v4", TestContext.Current.CancellationToken);
            await connection.GetDatabase().StreamTrimAsync(
                $"blazorhyper:{ns}:events",
                1,
                useApproximateMaxLength: false);
            await second.ReconnectAsync(TestContext.Current.CancellationToken);
            Assert.Equal("v4", (await second.GetAsync("key", TestContext.Current.CancellationToken)).Value);
            Assert.True(second.Snapshot().Clears > 0);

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

    [Fact]
    public async Task Multiplexer_recovers_after_server_kills_live_client_connections()
    {
        string? configuration = Environment.GetEnvironmentVariable("BLAZORHYPER_REDIS_TEST");
        Assert.SkipUnless(
            !string.IsNullOrWhiteSpace(configuration),
            "Set BLAZORHYPER_REDIS_TEST to a reachable Redis connection string.");
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(configuration!);
        IDatabase database = connection.GetDatabase();
        RedisKey key = "blazorhyper:test-reconnect:" + Guid.NewGuid().ToString("n");
        try
        {
            await database.StringSetAsync(key, "survives");
            try
            {
                _ = await database.ExecuteAsync("CLIENT", "KILL", "TYPE", "normal", "SKIPME", "no");
            }
            catch (RedisConnectionException)
            {
                // The command intentionally terminates the connection carrying its response.
            }
            string? recovered = null;
            await WaitUntilAsync(
                async () =>
                {
                    try
                    {
                        recovered = await database.StringGetAsync(key);
                        return recovered == "survives";
                    }
                    catch (RedisConnectionException)
                    {
                        return false;
                    }
                },
                TestContext.Current.CancellationToken);
            Assert.Equal("survives", recovered);
        }
        finally
        {
            await database.KeyDeleteAsync(key);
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

    private sealed class SynchronizingNode(string id, Barrier barrier) : IGenerationNode
    {
        public string NodeId { get; } = id;

        public async ValueTask<bool> StageAsync(
            GenerationPointer candidate,
            CancellationToken cancellationToken)
        {
            return await Task.Run(
                () => barrier.SignalAndWait(TimeSpan.FromSeconds(10), cancellationToken),
                cancellationToken);
        }

        public ValueTask CommitAsync(
            GenerationPointer candidate,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask AbortAsync(
            GenerationPointer candidate,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
