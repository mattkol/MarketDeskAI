using System.Windows.Threading;
using System.Collections.Concurrent;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Dispatching;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class TaskRunnerTests
{
    [Fact]
    public async Task Execute_RunsOffTheUiDispatcher()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var workThreadId = 0;

        await runner.Execute(
            _ => { workThreadId = Environment.CurrentManagedThreadId; });

        Assert.NotEqual(uiThread.ThreadId, workThreadId);
    }

    [Fact]
    public async Task Execute_AwaitsContinuationOnUiDispatcher()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var backgroundThreadId = 0;
        var continuationThreadId = 0;
        var resumedContinuationThreadId = 0;
        var receivedResult = 0;

        await runner.Execute(
            backgroundWork: _ =>
            {
                backgroundThreadId = Environment.CurrentManagedThreadId;
                return 42;
            },
            uiContinuation: async (result, cancellationToken) =>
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
    public async Task ExecuteAsync_DispatchesResultAndAwaitsContinuation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var asyncWorkThreadId = 0;
        var continuationThreadId = 0;
        var receivedResult = 0;

        var operation = await uiThread.Dispatcher.InvokeAsync(() => runner.ExecuteAsync(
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
            })).Task;
        await operation;

        Assert.NotEqual(uiThread.ThreadId, asyncWorkThreadId);
        Assert.Equal(uiThread.ThreadId, continuationThreadId);
        Assert.Equal(84, receivedResult);
    }

    [Fact]
    public async Task SynchronousResultContinuationRunsOnUiAndPropagatesFailures()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var expected = new object();
        object? received = null;
        await runner.ExecuteAsync(
            _ => Task.FromResult(expected),
            result =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                received = result;
            });
        Assert.Same(expected, received);

        var error = new InvalidOperationException("UI failed");
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteAsync(_ => Task.FromResult(expected),
                (object _) => throw error));
        Assert.Same(error, thrown);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var called = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync(_ => { called = true; return Task.FromResult(expected); },
                _ => called = true, cancellation.Token));
        Assert.False(called);
    }

    [Fact]
    public async Task ExecuteAsync_StartsAsyncWorkOffUiWithoutBlockingIt()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var delegateThreadId = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var operation = await uiThread.Dispatcher.InvokeAsync(() => runner.ExecuteAsync(async cancellationToken =>
        {
            delegateThreadId = Environment.CurrentManagedThreadId;
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5), cancellationToken))
                throw new TimeoutException("Work was not released.");
            await Task.Yield();
            return 42;
        })).Task;

        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await uiThread.Dispatcher.InvokeAsync(() => { }).Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEqual(uiThread.ThreadId, delegateThreadId);
            release.Set();
            var result = await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(42, result);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task ExecuteAsync_NativeWorkAndAsyncUiContinuationAreBothAwaited()
    {
        using var uiThread = new DispatcherThread();
        using var cancellation = new CancellationTokenSource();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var workThread = 0;
        var workCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uiStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uiCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var operation = runner.ExecuteAsync(
            asyncWork: async token =>
            {
                workThread = Environment.CurrentManagedThreadId;
                Assert.Equal(cancellation.Token, token);
                await workCompleted.Task.ConfigureAwait(false);
            },
            uiContinuation: async token =>
            {
                Assert.Equal(cancellation.Token, token);
                Assert.True(uiThread.Dispatcher.CheckAccess());
                uiStarted.SetResult();
                await uiCompleted.Task;
                Assert.True(uiThread.Dispatcher.CheckAccess());
            },
            cancellationToken: cancellation.Token);

        Assert.False(uiStarted.Task.IsCompleted);
        workCompleted.SetResult();
        await uiStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(operation.IsCompleted);
        uiCompleted.SetResult();
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(uiThread.ThreadId, workThread);
    }

    [Fact]
    public async Task ExecuteAsync_AwaitsSingleArgumentAsyncResultContinuation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = 0;
        var operation = runner.ExecuteAsync(
            asyncWork: _ => Task.FromResult(42),
            uiContinuation: async result =>
            {
                entered.SetResult();
                await release.Task;
                received = result;
            });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(operation.IsCompleted);
        release.SetResult();
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(42, received);
    }

    [Fact]
    public async Task ExecuteAsync_AwaitsAsyncUiActionAndIndeterminateResultContinuation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var releaseAction = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = runner.ExecuteOnUIOnlyAsync(async () =>
        {
            Assert.True(uiThread.Dispatcher.CheckAccess());
            actionStarted.SetResult();
            await releaseAction.Task;
        });
        await actionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(action.IsCompleted);
        releaseAction.SetResult();
        await action.WaitAsync(TimeSpan.FromSeconds(5));

        var releaseContinuation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continuationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = 0;
        var operation = runner.ExecuteAsync(
            asyncWork: _ => Task.FromResult(42),
            uiContinuation: async result =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                continuationStarted.SetResult();
                await releaseContinuation.Task;
                received = result;
            },
            onProgress: value => Assert.Null(value));
        await continuationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(operation.IsCompleted);
        releaseContinuation.SetResult();
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(42, received);
    }

    [Fact]
    public async Task Execute_SynchronousWorkThenAsyncUiContinuationUsesSeparateThreads()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var workThread = 0;
        var uiThreadId = 0;
        await runner.Execute(
            backgroundWork: _ => { workThread = Environment.CurrentManagedThreadId; },
            uiContinuation: async token =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                await Task.Yield();
                uiThreadId = Environment.CurrentManagedThreadId;
            });
        Assert.NotEqual(uiThread.ThreadId, workThread);
        Assert.Equal(uiThread.ThreadId, uiThreadId);
    }

    [Fact]
    public async Task ExecuteOnUIOnlyAsync_DispatchesAndAwaitsUiContinuation()
    {
        using var uiThread = new DispatcherThread();
        using var cancellation = new CancellationTokenSource();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = runner.ExecuteOnUIOnlyAsync(
            async token =>
            {
                Assert.Equal(cancellation.Token, token);
                Assert.True(uiThread.Dispatcher.CheckAccess());
                started.SetResult();
                await release.Task;
                Assert.True(uiThread.Dispatcher.CheckAccess());
            },
            cancellationToken: cancellation.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(operation.IsCompleted);
        release.SetResult();
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ExecuteOnUIOnlyAsync_TokenAwareUiContinuationRunsOnUi()
    {
        using var uiThread = new DispatcherThread();
        using var cancellation = new CancellationTokenSource();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var called = false;
        await runner.ExecuteOnUIOnlyAsync(
            token =>
            {
                Assert.Equal(cancellation.Token, token);
                Assert.True(uiThread.Dispatcher.CheckAccess());
                called = true;
                return Task.CompletedTask;
            },
            cancellationToken: cancellation.Token);
        Assert.True(called);
    }

    [Fact]
    public async Task ExecuteOnUIOnlyAsync_PropagatesUiFailureAndCancellation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var error = new InvalidOperationException("UI failed");
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteOnUIOnlyAsync(_ => Task.FromException(error)));
        Assert.Same(error, thrown);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var called = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteOnUIOnlyAsync(_ =>
            {
                called = true;
                return Task.CompletedTask;
            }, cancellationToken: cancellation.Token));
        Assert.False(called);
    }

    [Fact]
    public async Task ExecuteOnUIOnlyAsync_CancelsAnAwaitedUiCallback()
    {
        using var uiThread = new DispatcherThread();
        using var cancellation = new CancellationTokenSource();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = runner.ExecuteOnUIOnlyAsync(async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }, cancellation.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
    }

    [Fact]
    public async Task ExecuteOnUIOnly_AwaitsSynchronousUiAction()
    {
        using var uiThread = new DispatcherThread();
        using var release = new ManualResetEventSlim();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = runner.ExecuteOnUIOnly(() =>
        {
            Assert.True(uiThread.Dispatcher.CheckAccess());
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(operation.IsCompleted);
        }
        finally
        {
            release.Set();
        }
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ExecuteOnUIOnly_RejectsAsyncCallbacksRatherThanLosingTheirTasks()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        Action asyncVoid = async () => await Task.Yield();
        Assert.Throws<ArgumentException>(() => { _ = runner.ExecuteOnUIOnly(asyncVoid); });
        Assert.Throws<ArgumentException>(() => { _ = runner.ExecuteOnUIOnly(async () => await Task.Yield()); });
        Assert.Throws<ArgumentException>(() => { _ = runner.ExecuteOnUIOnly(() => Task.FromException(new InvalidOperationException())); });
        Assert.Throws<ArgumentException>(() => { _ = runner.ExecuteOnUIOnly(() => Task.FromResult(42)); });
        Assert.Throws<ArgumentException>(() => { _ = runner.ExecuteOnUIOnly(() => ValueTask.CompletedTask); });
        Assert.Throws<ArgumentNullException>(() => { _ = runner.ExecuteOnUIOnly((Action)null!); });
        Assert.Throws<ArgumentNullException>(() => { _ = runner.ExecuteOnUIOnlyAsync((Func<Task>)null!); });
    }

    [Fact]
    public async Task Execute_SynchronousWorkFailureOrCancellationSkipsUiContinuation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var error = new InvalidOperationException("work failed");
        var called = false;
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.Execute(backgroundWork: _ => throw error, uiContinuation: _ =>
            {
                called = true;
                return Task.CompletedTask;
            }));
        Assert.Same(error, thrown);
        Assert.False(called);

        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.Execute(backgroundWork: _ => cancellation.Cancel(), uiContinuation: _ =>
            {
                called = true;
                return Task.CompletedTask;
            }, cancellationToken: cancellation.Token));
        Assert.False(called);
    }

    [Fact]
    public async Task NullWorkOrContinuationIsRejectedWhenRequired()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        Assert.Throws<ArgumentNullException>(() => { _ = runner.Execute(backgroundWork: (Action<CancellationToken>)null!); });
        Assert.Throws<ArgumentNullException>(() => { _ = runner.ExecuteAsync(asyncWork: (Func<CancellationToken, Task>)null!); });

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.Execute(backgroundWork: null!, uiContinuation: _ => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.ExecuteAsync(asyncWork: (Func<CancellationToken, Task>)null!, uiContinuation: _ => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.Execute<int>(backgroundWork: null!, uiContinuation: (_, _) => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.ExecuteAsync<int>(asyncWork: null!, uiContinuation: (_, _) => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.ExecuteAsync(asyncWork: null!, uiContinuation: () => { }));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.ExecuteAsync(asyncWork: null!, uiContinuation: () => Task.CompletedTask));

        var workCalled = false;
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.Execute(backgroundWork: _ => workCalled = true, uiContinuation: (Func<CancellationToken, Task>)null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            runner.ExecuteAsync(asyncWork: _ => { workCalled = true; return Task.CompletedTask; },
                uiContinuation: (Func<CancellationToken, Task>)null!));
        Assert.False(workCalled);
    }

    [Fact]
    public void ExecuteRejectsAsyncDelegates()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        Action asyncVoid = () => { _ = runner.Execute(backgroundWork: async _ => await Task.Yield()); };
        Action taskResult = () => { _ = runner.Execute<Task<int>>(backgroundWork: _ => Task.FromResult(42)); };
        Action valueTaskResult = () => { _ = runner.Execute<ValueTask<int>>(backgroundWork: _ => ValueTask.FromResult(42)); };
        Assert.Throws<ArgumentException>(asyncVoid);
        Assert.Throws<ArgumentException>(taskResult);
        Assert.Throws<ArgumentException>(valueTaskResult);
    }

    [Fact]
    public async Task Execute_ThrowingSynchronousDelegateRunsInBackground()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var workThread = 0;
        var operation = await uiThread.Dispatcher.InvokeAsync(() =>
            runner.Execute(backgroundWork: _ =>
            {
                workThread = Environment.CurrentManagedThreadId;
                throw new InvalidOperationException();
            })).Task;
        await Assert.ThrowsAsync<InvalidOperationException>(() => operation);
        Assert.NotEqual(uiThread.ThreadId, workThread);
    }

    [Fact]
    public async Task ExecuteOnUIOnly_DispatchesAndPropagatesErrorsAndCancellation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var called = false;
        await runner.ExecuteOnUIOnly(() =>
        {
            Assert.True(uiThread.Dispatcher.CheckAccess());
            called = true;
        });
        Assert.True(called);
        called = false;
        await runner.ExecuteOnUIOnly(() => called = true);
        Assert.True(called);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteOnUIOnly((Action)(() => throw new InvalidOperationException("UI failed"))));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteOnUIOnly((Action)(() => throw new InvalidOperationException("Must not run")), cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task ExecuteAsync_NoOpBackgroundWorkRunsBeforeUiContinuation()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var workThread = 0;
        var uiCalled = false;
        var operation = await uiThread.Dispatcher.InvokeAsync(() => runner.ExecuteAsync(
            asyncWork: _ =>
            {
                workThread = Environment.CurrentManagedThreadId;
                return Task.CompletedTask;
            },
            uiContinuation: () =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                Assert.NotEqual(0, workThread);
                uiCalled = true;
            })).Task;
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(uiThread.ThreadId, workThread);
        Assert.True(uiCalled);
    }

    [Fact]
    public async Task TickerOperationsApplyResultsErrorsAndCleanupOnUiDispatcher()
    {
        using var uiThread = new DispatcherThread();
        var service = new PendingTickerData();
        var budget = new AsyncBudget();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var viewModel = new TickerSearchPageViewModel(service,
            new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), budget, runner);
        var wrongThread = new ConcurrentQueue<string>();
        var changed = new ConcurrentBag<string>();
        viewModel.PropertyChanged += (_, e) =>
        {
            changed.Add(e.PropertyName ?? "");
            if (!uiThread.Dispatcher.CheckAccess()) wrongThread.Enqueue(e.PropertyName ?? "");
        };
        viewModel.Results.CollectionChanged += (_, _) =>
        {
            if (!uiThread.Dispatcher.CheckAccess()) wrongThread.Enqueue("Results");
        };

        async Task<Task> StartOnUi(Func<Task> start) =>
            await uiThread.Dispatcher.InvokeAsync(() =>
            {
                SynchronizationContext.SetSynchronizationContext(null);
                return start();
            }).Task;

        var restore = await StartOnUi(viewModel.InitializeCatalogAsync);
        service.Catalog.SetResult(TickerPage());
        await restore.WaitAsync(TimeSpan.FromSeconds(5));

        var search = await StartOnUi(viewModel.SearchCommand.ExecuteAsync);
        await service.SearchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.Search.SetResult(TickerPage());
        await search.WaitAsync(TimeSpan.FromSeconds(5));

        var detail = await StartOnUi(() =>
        {
            viewModel.SelectedTicker = viewModel.Results.Single();
            return viewModel.DetailCommand.ExecuteAsync();
        });
        await service.DetailStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.Detail.SetResult(new MarketSnapshot<Ticker>(
            new Ticker("DEMO", "Demo", "XNAS"), "Sample", DateTimeOffset.UtcNow, false));
        await detail.WaitAsync(TimeSpan.FromSeconds(5));

        var history = await StartOnUi(viewModel.HistoryCommand.ExecuteAsync);
        await service.HistoryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.History.SetResult(new MarketSnapshot<MarketPage<EodBar>>(
            new MarketPage<EodBar>([], 0, 0, 0), "Sample", DateTimeOffset.UtcNow, false));
        await history.WaitAsync(TimeSpan.FromSeconds(5));

        budget.Fail = true;
        var failingSearch = await StartOnUi(viewModel.RefreshSearchCommand.ExecuteAsync);
        await service.FailingSearchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        service.FailingSearch.SetException(new IOException("storage failed"));
        await failingSearch.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(wrongThread);
        Assert.Contains(nameof(viewModel.SearchStatus), changed);
        Assert.Contains(nameof(viewModel.Detail), changed);
        Assert.Contains(nameof(viewModel.HistoryStatus), changed);
        Assert.Contains(nameof(viewModel.BudgetStatus), changed);
        Assert.Contains(nameof(viewModel.IsBusy), changed);
        Assert.Contains("Search failed", viewModel.Status);
        Assert.Contains("ledger unavailable", viewModel.BudgetStatus);
        Assert.False(viewModel.IsBusy);
    }

    private static MarketSnapshot<MarketPage<Ticker>> TickerPage() =>
        new(new MarketPage<Ticker>([new Ticker("DEMO", "Demo", "XNAS")], 0, 1, 1),
            "Sample", DateTimeOffset.UtcNow, false);

    private sealed class AsyncBudget : IRequestBudget
    {
        public int Limit => 100;
        public bool Fail { get; set; }
        public async Task<int> GetUsedAsync(CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (Fail) throw new IOException("ledger failed");
            return 1;
        }
    }

    private sealed class PendingTickerData : IMarketDataService
    {
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>?> Catalog { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>> Search { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>> FailingSearch { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MarketSnapshot<Ticker>> Detail { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<MarketSnapshot<MarketPage<EodBar>>> History { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FailingSearchStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DetailStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource HistoryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => Catalog.Task;
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            if (refresh)
            {
                FailingSearchStarted.SetResult();
                return FailingSearch.Task;
            }
            SearchStarted.SetResult();
            return Search.Task;
        }
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token)
        {
            DetailStarted.SetResult();
            return Detail.Task;
        }
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            HistoryStarted.SetResult();
            return History.Task;
        }
    }

    [Fact]
    public async Task ExecuteAsync_PropagatesCancellationAndSynchronousWorkHonorsPreCanceledToken()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        using var cancellationSource = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = runner.ExecuteAsync(async cancellationToken =>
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
        var canceledBackgroundWork = runner.Execute(
            backgroundWork: _ => { synchronousWorkStarted = true; },
            cancellationToken: preCanceledSource.Token);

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
            () => runner.Execute(backgroundWork: _ => throw backgroundException));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.ExecuteAsync(_ => Task.FromException(backgroundException)));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.Execute(
                backgroundWork: _ => 42,
                uiContinuation: (_, _) => Task.FromException(uiException)));
    }

    [Fact]
    public async Task ProgressIsAwaitedAndDeliveredOnUiDispatcherWithoutLateUpdates()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var values = new List<double?>();
        Func<double?, Task>? reportAfterCompletion = null;

        await runner.ExecuteAsync(async (report, _) =>
        {
            reportAfterCompletion = report;
            await Task.Run(async () =>
            {
                await report(null);
                await report(0.5);
                await report(1);
            });
        }, value =>
        {
            Assert.True(uiThread.Dispatcher.CheckAccess());
            values.Add(value);
        });

        await reportAfterCompletion!(0.75);
        Assert.Equal(new double?[] { null, 0.5, 1 }, values);
    }

    [Fact]
    public async Task ProgressAndResultAreDeliveredOnUiAndContinuationIsAwaited()
    {
        using var uiThread = new DispatcherThread();
        using var cancellation = new CancellationTokenSource();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var expected = new object();
        var workThread = 0;
        var progress = new List<double?>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        object? received = null;
        Func<double?, Task>? lateReport = null;

        var operation = runner.ExecuteAsync(
            async (report, token) =>
            {
                workThread = Environment.CurrentManagedThreadId;
                Assert.Equal(cancellation.Token, token);
                lateReport = report;
                await report(null).ConfigureAwait(false);
                await report(0.5).ConfigureAwait(false);
                return expected;
            },
            async (result, token) =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                Assert.Equal(cancellation.Token, token);
                received = result;
                entered.SetResult();
                await release.Task;
                Assert.True(uiThread.Dispatcher.CheckAccess());
            },
            value =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                progress.Add(value);
            }, cancellation.Token);

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(operation.IsCompleted);
        release.SetResult();
        await operation.WaitAsync(TimeSpan.FromSeconds(5));
        await lateReport!(1);
        Assert.NotEqual(uiThread.ThreadId, workThread);
        Assert.Same(expected, received);
        Assert.Equal(new double?[] { null, 0.5 }, progress);
    }

    [Fact]
    public async Task IndeterminateProgressPrecedesWorkAndResultRunsOnUi()
    {
        using var uiThread = new DispatcherThread();
        using var releaseProgress = new ManualResetEventSlim();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var progressEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = new object();
        object? received = null;
        var operation = runner.ExecuteAsync(
            _ =>
            {
                workStarted.SetResult();
                return Task.FromResult(expected);
            },
            result =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                received = result;
            },
            progress =>
            {
                Assert.True(uiThread.Dispatcher.CheckAccess());
                Assert.Null(progress);
                progressEntered.SetResult();
                if (!releaseProgress.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Progress was not released.");
            });
        try
        {
            await progressEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(workStarted.Task.IsCompleted);
            releaseProgress.Set();
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Same(expected, received);
        }
        finally
        {
            releaseProgress.Set();
        }
    }

    [Fact]
    public async Task IndeterminateProgressFailuresAndCancellationPreventWork()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var error = new InvalidOperationException("progress failed");
        var called = false;
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteAsync(
                _ => { called = true; return Task.FromResult(1); },
                _ => called = true, _ => throw error));
        Assert.Same(error, thrown);
        Assert.False(called);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync(
                _ => { called = true; return Task.FromResult(1); },
                _ => called = true, _ => called = true, cancellation.Token));
        Assert.False(called);
    }

    [Fact]
    public async Task ProgressResultCancellationPreventsWorkOrUiHandoff()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var called = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync(
                (_, _) => { called = true; return Task.FromResult(1); },
                (_, _) => { called = true; return Task.CompletedTask; }, _ => { }, canceled.Token));
        Assert.False(called);

        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = runner.ExecuteAsync(
            async (_, _) =>
            {
                started.SetResult();
                await release.Task.ConfigureAwait(false);
                return 42;
            },
            (_, _) => { called = true; return Task.CompletedTask; }, _ => { }, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        Assert.False(called);
    }

    [Theory]
    [InlineData("work")]
    [InlineData("progress")]
    [InlineData("continuation")]
    public async Task ProgressResultPropagatesFailures(string failure)
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var expected = new InvalidOperationException(failure);
        var uiCalled = false;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteAsync(
                async (report, _) =>
                {
                    if (failure == "work") throw expected;
                    await report(0.5).ConfigureAwait(false);
                    return 42;
                },
                (_, _) =>
                {
                    uiCalled = true;
                    return Task.FromException(expected);
                },
                _ => { if (failure == "progress") throw expected; }));
        Assert.Same(expected, error);
        Assert.Equal(failure == "continuation", uiCalled);
    }

    [Fact]
    public async Task ConcurrentProgressResultsDoNotCrossBetweenOperations()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var firstResult = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondResult = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<string>();
        var first = runner.ExecuteAsync(
            (_, _) => firstResult.Task,
            (result, _) => { received.Add($"first:{result}"); return Task.CompletedTask; },
            _ => { });
        var second = runner.ExecuteAsync(
            (_, _) => secondResult.Task,
            (result, _) => { received.Add($"second:{result}"); return Task.CompletedTask; },
            _ => { });
        secondResult.SetResult("B");
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        firstResult.SetResult("A");
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "second:B", "first:A" }, received);
    }

    [Fact]
    public async Task ProgressPropagatesCancellationErrorsAndInvalidValues()
    {
        using var uiThread = new DispatcherThread();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var started = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runner.ExecuteAsync((_, _) =>
            {
                started = true;
                return Task.CompletedTask;
            }, _ => { }, canceled.Token));
        Assert.False(started);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            runner.ExecuteAsync((report, _) => report(double.NaN), _ => { }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            runner.ExecuteAsync((report, _) => report(1.1), _ => { }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteAsync((report, _) => report(0.5),
                _ => throw new InvalidOperationException("progress failed")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ExecuteAsync((_, _) => Task.FromException(new InvalidOperationException("work failed")), _ => { }));
    }

    [Fact]
    public async Task QueuedProgressFromFinishedOperationDoesNotOverwriteAnotherOperation()
    {
        using var uiThread = new DispatcherThread();
        using var releaseDispatcher = new ManualResetEventSlim();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = uiThread.Dispatcher.InvokeAsync(() =>
        {
            blocked.SetResult();
            releaseDispatcher.Wait(TimeSpan.FromSeconds(5));
        });
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var values = new List<double?>();
        Task? queuedReport = null;
        try
        {
            await runner.ExecuteAsync((report, _) =>
            {
                queuedReport = report(0.25);
                return Task.CompletedTask;
            }, values.Add);

            var other = runner.ExecuteAsync((report, _) => report(0.75), values.Add);
            releaseDispatcher.Set();
            await Task.WhenAll(queuedReport!, other).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(new double?[] { 0.75 }, values);
        }
        finally
        {
            releaseDispatcher.Set();
        }
    }

    [Fact]
    public async Task ProgressWorkPropagatesCancellationAfterStarting()
    {
        using var uiThread = new DispatcherThread();
        using var cancellation = new CancellationTokenSource();
        var runner = new TaskRunner(new UIDispatcher(uiThread.Dispatcher));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = runner.ExecuteAsync(async (report, token) =>
        {
            await report(null);
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }, _ => { }, cancellation.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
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
