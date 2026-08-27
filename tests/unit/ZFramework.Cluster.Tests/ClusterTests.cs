using Xunit;

namespace ZFramework.Cluster.Tests;

public sealed class ClusterTests
{
    [Fact]
    public async Task Invalidate_strategy_rereads_source_of_truth_and_update_strategy_keeps_local_hit()
    {
        await using var backend = new InMemoryClusterMapBackend<string, string>();
        await using var writer = new ClusterLocalMap<string, string>(backend);
        await using var invalidate = new ClusterLocalMap<string, string>(backend);
        await using var update = new ClusterLocalMap<string, string>(
            backend,
            NearCacheOptions.Default with { SyncStrategy = NearCacheSyncStrategy.Update });

        await writer.SetAsync("customer", "v1", TestContext.Current.CancellationToken);
        Assert.Equal("v1", (await invalidate.GetAsync("customer", TestContext.Current.CancellationToken)).Value);
        Assert.Equal("v1", (await update.GetAsync("customer", TestContext.Current.CancellationToken)).Value);

        await writer.SetAsync("customer", "v2", TestContext.Current.CancellationToken);
        Assert.Equal("v2", (await invalidate.GetAsync("customer", TestContext.Current.CancellationToken)).Value);
        Assert.Equal("v2", (await update.GetAsync("customer", TestContext.Current.CancellationToken)).Value);
        Assert.True(invalidate.Snapshot().Invalidations > 0);
        Assert.True(update.Snapshot().Updates > 0);
        Assert.True(update.Snapshot().Hits > 0);
    }

    [Fact]
    public async Task Reconnect_replays_when_retained_and_clears_when_replay_window_was_lost()
    {
        await using var backend = new InMemoryClusterMapBackend<string, string>(replayRetention: 2);
        await using var map = new ClusterLocalMap<string, string>(backend);
        await backend.SetAsync("a", "1", TestContext.Current.CancellationToken);
        _ = await map.GetAsync("a", TestContext.Current.CancellationToken);
        map.SimulateDisconnect();
        await backend.SetAsync("a", "2", TestContext.Current.CancellationToken);
        await map.ReconnectAsync(TestContext.Current.CancellationToken);
        Assert.Equal("2", (await map.GetAsync("a", TestContext.Current.CancellationToken)).Value);

        map.SimulateDisconnect();
        await backend.SetAsync("b", "1", TestContext.Current.CancellationToken);
        await backend.SetAsync("c", "1", TestContext.Current.CancellationToken);
        await backend.SetAsync("d", "1", TestContext.Current.CancellationToken);
        await map.ReconnectAsync(TestContext.Current.CancellationToken);
        Assert.True(map.Snapshot().Clears > 0);
    }

    [Fact]
    public async Task Capacity_is_bounded_and_negative_cache_is_opt_in()
    {
        await using var backend = new InMemoryClusterMapBackend<int, string>();
        await using var map = new ClusterLocalMap<int, string>(
            backend,
            NearCacheOptions.Default with { Capacity = 2, CacheMisses = false });
        for (int index = 0; index < 3; index++)
        {
            await map.SetAsync(index, index.ToString(), TestContext.Current.CancellationToken);
        }

        Assert.True(map.Snapshot().Count <= 2);
        Assert.True(map.Snapshot().Evictions > 0);
        _ = await map.GetAsync(99, TestContext.Current.CancellationToken);
        _ = await map.GetAsync(99, TestContext.Current.CancellationToken);
        Assert.True(map.Snapshot().Misses >= 2);
    }

    [Fact]
    public async Task Generation_publish_requires_all_nodes_and_uses_fencing_CAS()
    {
        var store = new InMemoryGenerationCoordinationStore();
        var coordinator = new GenerationCoordinator("coordinator", store);
        var first = new TestNode("a", ready: true);
        var rejected = new TestNode("b", ready: false);
        GenerationPublishResult failed = await coordinator.PublishAsync(
            1,
            "hash-1",
            [first, rejected],
            TestContext.Current.CancellationToken);
        Assert.False(failed.Committed);
        Assert.True(first.Aborted);
        Assert.Null(await store.GetActiveAsync(TestContext.Current.CancellationToken));

        var second = new TestNode("b", ready: true);
        GenerationPublishResult committed = await coordinator.PublishAsync(
            2,
            "hash-2",
            [first = new TestNode("a", true), second],
            TestContext.Current.CancellationToken);
        Assert.True(committed.Committed);
        Assert.True(first.Committed);
        Assert.True(second.Committed);
        Assert.Equal(1, (await store.GetActiveAsync(TestContext.Current.CancellationToken))!.Epoch);
    }

    private sealed class TestNode(string nodeId, bool ready) : IGenerationNode
    {
        public string NodeId { get; } = nodeId;
        public bool Aborted { get; private set; }
        public bool Committed { get; private set; }
        public ValueTask<bool> StageAsync(GenerationPointer candidate, CancellationToken cancellationToken) =>
            ValueTask.FromResult(ready);
        public ValueTask CommitAsync(GenerationPointer candidate, CancellationToken cancellationToken)
        {
            Committed = true;
            return ValueTask.CompletedTask;
        }
        public ValueTask AbortAsync(GenerationPointer candidate, CancellationToken cancellationToken)
        {
            Aborted = true;
            return ValueTask.CompletedTask;
        }
    }
}
