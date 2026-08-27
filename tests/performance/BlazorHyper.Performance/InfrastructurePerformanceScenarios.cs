using System.Text.Json;
using ZFramework.Cluster;
using ZFramework.Observability;

namespace BlazorHyper.Performance;

internal static class InfrastructurePerformanceScenarios
{
    public static async ValueTask<IReadOnlyList<PerformanceMetric>> RunAsync() =>
        [
            await NearCacheHitsAsync().ConfigureAwait(false),
            await NearCacheInvalidationsAsync().ConfigureAwait(false),
            await McpTimelinePaginationAsync().ConfigureAwait(false)
        ];

    private static async ValueTask<PerformanceMetric> NearCacheHitsAsync()
    {
        await using var backend = new InMemoryClusterMapBackend<string, string>();
        await using var map = new ClusterLocalMap<string, string>(backend);
        await map.SetAsync("customer", "Ada").ConfigureAwait(false);
        _ = await map.GetAsync("customer").ConfigureAwait(false);
        return await Program.MeasureAsync(
            "near_cache_hits_100k",
            "100,000 local Near Cache hits",
            100_000,
            async () =>
            {
                for (int index = 0; index < 100_000; index++)
                {
                    ClusterValue<string> value = await map.GetAsync("customer").ConfigureAwait(false);
                    Program.Require(value.Value == "Ada", "Near Cache returned an invalid value.");
                }

                NearCacheStats stats = map.Snapshot();
                Program.Require(stats.Hits >= 100_000, "Near Cache did not record all hits.");
                return Facts(("hits", stats.Hits), ("misses", stats.Misses), ("entries", stats.Count));
            }).ConfigureAwait(false);
    }

    private static async ValueTask<PerformanceMetric> NearCacheInvalidationsAsync()
    {
        await using var backend = new InMemoryClusterMapBackend<string, string>();
        await using var writer = new ClusterLocalMap<string, string>(backend);
        await using var reader = new ClusterLocalMap<string, string>(backend);
        await writer.SetAsync("customer", "0").ConfigureAwait(false);
        _ = await reader.GetAsync("customer").ConfigureAwait(false);
        return await Program.MeasureAsync(
            "near_cache_invalidations_1000",
            "1,000 writer updates synchronously invalidated in a second Near Cache",
            1_000,
            async () =>
            {
                for (int index = 1; index <= 1_000; index++)
                {
                    await writer.SetAsync("customer", index.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        .ConfigureAwait(false);
                    ClusterValue<string> value = await reader.GetAsync("customer").ConfigureAwait(false);
                    Program.Require(value.Value == index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "Near Cache invalidation exposed stale state.");
                }

                NearCacheStats stats = reader.Snapshot();
                Program.Require(stats.Invalidations >= 1_000, "Near Cache missed an invalidation.");
                return Facts(
                    ("invalidations", stats.Invalidations),
                    ("misses", stats.Misses),
                    ("lastSequence", stats.LastSequence));
            }).ConfigureAwait(false);
    }

    private static ValueTask<PerformanceMetric> McpTimelinePaginationAsync()
    {
        const int eventCount = 10_000;
        const int pageSize = 200;
        var timeline = new TimelineStore(eventCount);
        for (int index = 0; index < eventCount; index++)
        {
            timeline.Add(
                "performance",
                "snapshot",
                $"correlation-{index}",
                index,
                data: new System.Text.Json.Nodes.JsonObject
                {
                    ["index"] = index,
                    ["message"] = $"runtime-event-{index}"
                });
        }
        _ = JsonSerializer.SerializeToUtf8Bytes(
            timeline.Query(0, pageSize),
            JsonSerializerOptions.Web);

        return Program.MeasureAsync(
            "mcp_timeline_page_serialize_10k",
            "page and serialize 10,000 MCP timeline events in 200-item pages",
            eventCount,
            () =>
            {
                long cursor = 0;
                int pages = 0;
                int serializedEvents = 0;
                long serializedBytes = 0;
                while (true)
                {
                    IReadOnlyList<TimelineEvent> page = timeline.Query(cursor, pageSize);
                    if (page.Count == 0) break;
                    byte[] json = JsonSerializer.SerializeToUtf8Bytes(page, JsonSerializerOptions.Web);
                    serializedBytes += json.Length;
                    serializedEvents += page.Count;
                    pages++;
                    cursor = page[^1].Sequence;
                }

                Program.Require(serializedEvents == eventCount, "MCP timeline pagination lost events.");
                Program.Require(pages == eventCount / pageSize, "MCP timeline pagination produced an invalid page count.");
                return ValueTask.FromResult(Facts(
                    ("events", serializedEvents),
                    ("pages", pages),
                    ("pageSize", pageSize),
                    ("serializedBytes", serializedBytes),
                    ("nextCursor", cursor)));
            });
    }

    private static IReadOnlyDictionary<string, object?> Facts(
        params (string Key, object? Value)[] values) =>
        values.ToDictionary(static item => item.Key, static item => item.Value, StringComparer.Ordinal);
}
