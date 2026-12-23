using System.Threading.Tasks.Sources;
using Manifold.Generated;
using Microsoft.Extensions.DependencyInjection;

namespace Manifold.Cli.Tests;

public sealed class CliCompletionTests
{
    [Fact]
    public async Task Completed_value_task_is_consumed_exactly_once()
    {
        OneShotSource source = new();
        using ServiceProvider services = new ServiceCollection().AddSingleton<IValueTaskSource>(source).BuildServiceProvider();
        GeneratedCliInvoker invoker = new();
        Assert.True(invoker.TryInvokeFast(["completion", "value"], services, TestContext.Current.CancellationToken, out var invocation));
        Assert.True(invocation.IsCompletedSuccessfully);
        Assert.Equal(FastCliInvocationKind.None, (await invocation).Kind);
        Assert.Equal(1, source.Calls);
    }

    [Fact]
    public async Task Pending_tasks_are_awaited_and_failures_remain_observable()
    {
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ServiceProvider services = new ServiceCollection().AddSingleton(gate).BuildServiceProvider();
        GeneratedCliInvoker invoker = new();
        Assert.True(invoker.TryInvokeFast(["completion", "task"], services, TestContext.Current.CancellationToken, out var invocation));
        Assert.False(invocation.IsCompleted);
        InvalidOperationException expected = new("delayed failure");
        gate.SetException(expected);
        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(async () => await invocation));
    }

    [Fact]
    public async Task Synchronous_failures_keep_the_async_error_and_cancellation_contract()
    {
        GeneratedCliInvoker invoker = new();
        Assert.True(invoker.TryInvokeFast(["completion", "task"], null, TestContext.Current.CancellationToken, out var missing));
        Assert.True(missing.IsFaulted);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await missing);

        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        Assert.True(invoker.TryInvokeFast(["completion", "cancel"], null, cancellation.Token, out var canceled));
        Assert.True(canceled.IsCanceled);
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await canceled);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    private sealed class OneShotSource : IValueTaskSource
    {
        public int Calls { get; private set; }

        public ValueTaskSourceStatus GetStatus(short token) => ValueTaskSourceStatus.Succeeded;

        public void GetResult(short token) => Calls++;

        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => throw new InvalidOperationException("The operation already completed.");
    }
}
