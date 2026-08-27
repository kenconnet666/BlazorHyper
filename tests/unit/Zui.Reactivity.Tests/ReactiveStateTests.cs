using System.ComponentModel;
using Xunit;

namespace Zui.Reactivity.Tests;

public sealed class ReactiveStateTests
{
    [Fact]
    public void Generator_exposes_ordinary_csharp_properties()
    {
        var state = new TestState();
        var changes = new List<string?>();
        state.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        state.Search = "Ada";
        state.Count = 3;
        state.Error = "failed";
        state.Error = null;

        Assert.Equal("Ada", state.Search);
        Assert.Equal(3, state.Count);
        Assert.Equal(6, state.DoubleCount);
        Assert.Null(state.Error);
        Assert.Equal(
            [nameof(TestState.Search), nameof(TestState.Count), nameof(TestState.Error), nameof(TestState.Error)],
            changes);
        Assert.DoesNotContain(
            typeof(TestState).GetProperties(),
            static property => property.Name == "Value");
    }

    [Fact]
    public async Task Reaction_rebuilds_dynamic_dependencies()
    {
        var dispatcher = new ManualReactiveDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new TestState();
        state.Attach(runtime);

        int observed = 0;
        int invalidations = 0;
        ReactiveReaction? reaction = null;
        reaction = runtime.CreateReaction(
            "dynamic-test",
            () =>
            {
                invalidations++;
                observed = reaction!.Track(() => state.UseLeft ? state.Left : state.Right);
                return ValueTask.CompletedTask;
            });

        observed = reaction.Track(() => state.UseLeft ? state.Left : state.Right);
        Assert.Equal(1, observed);

        state.Right = 20;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, invalidations);

        state.UseLeft = false;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, invalidations);
        Assert.Equal(20, observed);

        state.Left = 10;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, invalidations);

        state.Right = 30;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, invalidations);
        Assert.Equal(30, observed);
    }

    [Fact]
    public async Task Transaction_batches_multiple_property_writes()
    {
        var dispatcher = new ManualReactiveDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new TestState();
        state.Attach(runtime);

        int invalidations = 0;
        ReactiveReaction reaction = runtime.CreateReaction(
            "batch-test",
            () =>
            {
                invalidations++;
                return ValueTask.CompletedTask;
            });
        reaction.Track(() =>
        {
            _ = state.Search;
            _ = state.Count;
        });

        runtime.Transaction(() =>
        {
            state.Search = "Grace";
            state.Count = 42;
            state.Count = 42;
        });

        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, invalidations);
        Assert.Equal(0, runtime.Snapshot().PendingCount);
    }

    [Fact]
    public async Task Computed_is_a_lazy_memoized_ordinary_property()
    {
        var dispatcher = new ManualReactiveDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new TestState();
        state.Attach(runtime);

        Assert.Equal(0, state.ComputeRuns);
        Assert.Equal(0, state.DoubleCount);
        Assert.Equal(0, state.DoubleCount);
        Assert.Equal(1, state.ComputeRuns);

        state.Count = 4;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, state.ComputeRuns);
        Assert.Equal(8, state.DoubleCount);
        Assert.Equal(2, state.ComputeRuns);
    }

    [Fact]
    public async Task Failed_tracking_keeps_the_last_successful_dependency_set()
    {
        var dispatcher = new ManualReactiveDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new TestState();
        state.Attach(runtime);

        int invalidations = 0;
        ReactiveReaction reaction = runtime.CreateReaction(
            "failed-tracking-test",
            () =>
            {
                invalidations++;
                return ValueTask.CompletedTask;
            });
        reaction.Track(() => _ = state.Left);

        Assert.Throws<InvalidOperationException>(
            () => reaction.Track(() =>
            {
                _ = state.Right;
                throw new InvalidOperationException("compose failed");
            }));

        state.Right = 20;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, invalidations);

        state.Left = 10;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, invalidations);
    }

    [Fact]
    public async Task Large_transaction_does_not_create_one_notification_per_write()
    {
        var dispatcher = new ManualReactiveDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new TestState();
        state.Attach(runtime);

        int invalidations = 0;
        ReactiveReaction reaction = runtime.CreateReaction(
            "large-batch-test",
            () =>
            {
                invalidations++;
                return ValueTask.CompletedTask;
            });
        reaction.Track(() => _ = state.Count);

        runtime.Transaction(() =>
        {
            for (int value = 1; value <= 100_000; value++)
            {
                state.Count = value;
            }
        });

        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal(100_000, state.Count);
        Assert.Equal(1, invalidations);
    }

    [Fact]
    public async Task Effect_disposes_previous_side_effect_before_rerun()
    {
        var dispatcher = new ManualReactiveDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new TestState();
        state.Attach(runtime);

        int runs = 0;
        int cleanups = 0;
        await using ReactiveEffect effect = await ReactiveEffect.StartAsync(
            runtime,
            "effect-test",
            () =>
            {
                _ = state.Count;
                runs++;
                return ReactiveCleanup.Create(() => cleanups++);
            });

        state.Count = 1;
        await runtime.FlushAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, runs);
        Assert.Equal(1, cleanups);

        await effect.DisposeAsync();
        Assert.Equal(2, cleanups);
    }

    [Fact]
    public async Task Resource_cancels_stale_request_and_keeps_latest_result()
    {
        var dispatcher = new ManualReactiveDispatcher();
        await using var runtime = new ReactiveRuntime(dispatcher);
        var state = new TestState();
        state.Attach(runtime);
        state.Search = "first";

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using Resource<string, string> resource = runtime.CreateResource(
            "search",
            () => state.Search,
            async (key, cancellationToken) =>
            {
                if (key == "first")
                {
                    firstStarted.SetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return "stale";
                }

                secondStarted.SetResult();
                return await releaseSecond.Task.WaitAsync(cancellationToken);
            });

        Task first = resource.RefreshAsync().AsTask();
        await firstStarted.Task;

        state.Search = "second";
        await runtime.FlushAsync(TestContext.Current.CancellationToken);
        await secondStarted.Task;
        releaseSecond.SetResult("latest");

        await first;
        await WaitUntilAsync(
            () => resource.State == ResourceState.Ready,
            TestContext.Current.CancellationToken);

        Assert.Equal("latest", resource.Data);
        Assert.Null(resource.Error);
    }

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken testCancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(testCancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private sealed class ManualReactiveDispatcher : IReactiveDispatcher
    {
        public void Post(Func<ValueTask> work)
        {
            // Tests explicitly flush, which also verifies that scheduling does not synchronously
            // re-enter a property setter.
        }
    }
}

[ReactiveState]
public sealed partial class TestState : ReactiveObject
{
    private int _computeRuns;

    [ReactiveProperty]
    private string _search = "";

    [ReactiveProperty]
    private int _count;

    [ReactiveProperty]
    private bool _useLeft = true;

    [ReactiveProperty]
    private int _left = 1;

    [ReactiveProperty]
    private int _right = 2;

    [ReactiveProperty]
    private string? _error;

    [ReactiveComputed(nameof(ComputeDoubleCount))]
    public partial int DoubleCount { get; }

    public int ComputeRuns => _computeRuns;

    private int ComputeDoubleCount()
    {
        _computeRuns++;
        return Count * 2;
    }
}
