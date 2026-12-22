using System.Windows.Threading;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Dispatching;

namespace MarketDeskAI.Tests;

public sealed class TaskRunnerTests
{
    [Fact]
    public async Task RunSynchronousInBackgroundAsync_RunsOffTheUiDispatcher()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var workThreadId = 0;

        await runner.RunSynchronousInBackgroundAsync(
            _ => workThreadId = Environment.CurrentManagedThreadId);

        Assert.NotEqual(uiThread.ThreadId, workThreadId);
    }

    [Fact]
    public async Task RunSynchronousInBackgroundWithResultThenOnUiAsync_AwaitsContinuationOnUiDispatcher()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var backgroundThreadId = 0;
        var continuationThreadId = 0;
        var resumedContinuationThreadId = 0;
        var receivedResult = 0;

        await runner.RunSynchronousInBackgroundWithResultThenOnUiAsync(
            _ =>
            {
                backgroundThreadId = Environment.CurrentManagedThreadId;
                return 42;
            },
            async (result, cancellationToken) =>
            {
                receivedResult = result;
                continuationThreadId = Environment.CurrentManagedThreadId;
                Assert.True(uiThread.Dispatcher.CheckAccess());
                Assert.IsAssignableFrom<DispatcherSynchronizationContext>(SynchronizationContext.Current);

                await Task.Delay(1, cancellationToken);

                resumedContinuationThreadId = Environment.CurrentManagedThreadId;
            });

        Assert.NotEqual(uiThread.ThreadId, backgroundThreadId);
        Assert.Equal(uiThread.ThreadId, continuationThreadId);
        Assert.Equal(uiThread.ThreadId, resumedContinuationThreadId);
        Assert.Equal(42, receivedResult);
    }

    [Fact]
    public async Task RunAsyncWithResultThenOnUiAsync_DispatchesResultAndAwaitsContinuation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var callingThreadId = Environment.CurrentManagedThreadId;
        var asyncWorkThreadId = 0;
        var continuationThreadId = 0;
        var receivedResult = 0;

        await runner.RunAsyncWithResultThenOnUiAsync(
            async cancellationToken =>
            {
                asyncWorkThreadId = Environment.CurrentManagedThreadId;
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
                return 84;
            },
            (result, _) =>
            {
                receivedResult = result;
                continuationThreadId = Environment.CurrentManagedThreadId;
                Assert.True(uiThread.Dispatcher.CheckAccess());
                return Task.CompletedTask;
            });

        Assert.Equal(callingThreadId, asyncWorkThreadId);
        Assert.Equal(uiThread.ThreadId, continuationThreadId);
        Assert.Equal(84, receivedResult);
    }

    [Fact]
    public async Task RunAsync_InvokesNativeAsyncDelegateWithoutTaskRun()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var callingThreadId = Environment.CurrentManagedThreadId;
        var delegateThreadId = 0;

        var result = await runner.RunAsync(async cancellationToken =>
        {
            delegateThreadId = Environment.CurrentManagedThreadId;
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            return 42;
        });

        Assert.Equal(callingThreadId, delegateThreadId);
        Assert.Equal(42, result);
    }

    [Fact]
    public async Task RunAsync_PropagatesCancellationAndSynchronousWorkHonorsPreCanceledToken()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        using var cancellationSource = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = runner.RunAsync(async cancellationToken =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }, cancellationSource.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellationSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);

        using var preCanceledSource = new CancellationTokenSource();
        preCanceledSource.Cancel();
        var synchronousWorkStarted = false;
        var canceledBackgroundWork = runner.RunSynchronousInBackgroundAsync(
            _ => synchronousWorkStarted = true,
            preCanceledSource.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledBackgroundWork);
        Assert.False(synchronousWorkStarted);
    }

    [Fact]
    public async Task WorkAndUiContinuationExceptions_PropagateThroughReturnedTasks()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var backgroundException = new InvalidOperationException("background failed");
        var uiException = new InvalidOperationException("continuation failed");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.RunSynchronousInBackgroundAsync(_ => throw backgroundException));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.RunAsync(_ => Task.FromException(backgroundException)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.RunSynchronousInBackgroundWithResultThenOnUiAsync(
                _ => 42,
                (_, _) => Task.FromException(uiException)));
    }

    private sealed class DispatcherThread : IDisposable
    {
        private readonly TaskCompletionSource<Dispatcher> _dispatcherReady =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Thread _thread;

        public DispatcherThread()
        {
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "MarketDeskAI test dispatcher"
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _ = Dispatcher;
        }

        public Dispatcher Dispatcher => _dispatcherReady.Task.GetAwaiter().GetResult();

        public int ThreadId { get; private set; }

        public void Dispose()
        {
            Dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            if (!_thread.Join(TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("The test dispatcher thread did not shut down.");
            }
        }

        private void Run()
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            ThreadId = Environment.CurrentManagedThreadId;
            _dispatcherReady.SetResult(dispatcher);
            Dispatcher.Run();
        }
    }
}
