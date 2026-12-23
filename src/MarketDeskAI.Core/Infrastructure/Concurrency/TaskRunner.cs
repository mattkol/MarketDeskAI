using MarketDeskAI.Core.Abstractions;
using System.Runtime.CompilerServices;

namespace MarketDeskAI.Core.Infrastructure.Concurrency;

public sealed class TaskRunner
{
    private readonly IUiDispatcher _uiDispatcher;

    public TaskRunner(IUiDispatcher uiDispatcher)
    {
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
    }

    /// <summary>Schedules synchronous work on a thread-pool thread and returns an awaitable task.</summary>
    public Task Execute(
        Action<CancellationToken> backgroundWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        EnsureSynchronous(backgroundWork, nameof(backgroundWork), nameof(ExecuteAsync));
        return Task.Run(() => backgroundWork(cancellationToken), cancellationToken);
    }

    /// <summary>Schedules synchronous work on a thread-pool thread and returns its result.</summary>
    public Task<TResult> Execute<TResult>(
        Func<CancellationToken, TResult> backgroundWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        if (IsAsyncResult(typeof(TResult)))
            throw new ArgumentException("Background work must be synchronous; use ExecuteAsync for async work.", nameof(backgroundWork));
        return Task.Run(() => backgroundWork(cancellationToken), cancellationToken);
    }

    /// <summary>Starts native async work on a thread-pool thread and awaits its completion.</summary>
    public Task ExecuteAsync(
        Func<CancellationToken, Task> asyncWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        return Task.Run(async () =>
        {
            var task = asyncWork(cancellationToken)
                ?? throw new InvalidOperationException("The asynchronous work delegate returned a null task.");
            await task.ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>Starts native async work on a thread-pool thread and returns its result.</summary>
    public Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        return Task.Run(async () =>
        {
            var task = asyncWork(cancellationToken)
                ?? throw new InvalidOperationException("The asynchronous work delegate returned a null task.");
            return await task.ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>Runs background work, then dispatches a synchronous action to the UI.</summary>
    public Task ExecuteAsync(
        Func<CancellationToken, Task> asyncWork,
        Action uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        EnsureSynchronous(uiContinuation, nameof(uiContinuation), nameof(ExecuteAsync));
        return ExecuteAsync(asyncWork, _ =>
        {
            uiContinuation();
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Runs background work, then awaits an asynchronous UI continuation.</summary>
    public Task ExecuteAsync(
        Func<CancellationToken, Task> asyncWork,
        Func<Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        return ExecuteAsync(asyncWork, _ => uiContinuation(), cancellationToken);
    }

    /// <summary>Reports a fraction from 0 to 1, or null when progress is unknown. Await each report.</summary>
    public async Task ExecuteAsync(
        Func<Func<double?, Task>, CancellationToken, Task> asyncWork,
        Action<double?> onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        ArgumentNullException.ThrowIfNull(onProgress);
        EnsureSynchronous(onProgress, nameof(onProgress));
        await ExecuteAsync(async (report, token) =>
        {
            var task = asyncWork(report, token)
                ?? throw new InvalidOperationException("The asynchronous work delegate returned a null task.");
            await task.ConfigureAwait(false);
            return true;
        }, onProgress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reports progress during native async work, then passes its result to an awaited UI continuation.</summary>
    public async Task ExecuteAsync<TResult>(
        Func<Func<double?, Task>, CancellationToken, Task<TResult>> asyncWork,
        Func<TResult, CancellationToken, Task> uiContinuation,
        Action<double?> onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);
        ArgumentNullException.ThrowIfNull(onProgress);
        EnsureSynchronous(onProgress, nameof(onProgress));

        var result = await ExecuteAsync(asyncWork, onProgress, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(
            uiCancellationToken => uiContinuation(result, uiCancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Shows indeterminate progress before native async work and applies its result on the UI.</summary>
    public Task ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        Action<TResult> uiContinuation,
        Action<double?> onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        EnsureSynchronous(uiContinuation, nameof(uiContinuation), nameof(ExecuteAsync));
        return ExecuteAsync(asyncWork, (result, _) =>
        {
            uiContinuation(result);
            return Task.CompletedTask;
        }, onProgress, cancellationToken);
    }

    /// <summary>Shows indeterminate progress before native async work and awaits its UI continuation.</summary>
    public Task ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        Func<TResult, Task> uiContinuation,
        Action<double?> onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        return ExecuteAsync(asyncWork, (result, _) => uiContinuation(result), onProgress, cancellationToken);
    }

    /// <summary>Shows indeterminate progress before native async work and awaits its UI continuation.</summary>
    public Task ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        Func<TResult, CancellationToken, Task> uiContinuation,
        Action<double?> onProgress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);
        ArgumentNullException.ThrowIfNull(onProgress);
        return ExecuteAsync(
            async (report, token) =>
            {
                await report(null).ConfigureAwait(false);
                var task = asyncWork(token)
                    ?? throw new InvalidOperationException("The asynchronous work delegate returned a null task.");
                return await task.ConfigureAwait(false);
            },
            uiContinuation,
            onProgress, cancellationToken);
    }

    private async Task<TResult> ExecuteAsync<TResult>(
        Func<Func<double?, Task>, CancellationToken, Task<TResult>> asyncWork,
        Action<double?> onProgress,
        CancellationToken cancellationToken)
    {
        var progressLock = new object();
        var active = 1;

        Task ReportAsync(double? fraction)
        {
            if (fraction is < 0 or > 1 || (fraction.HasValue && double.IsNaN(fraction.Value)))
                throw new ArgumentOutOfRangeException(nameof(fraction));
            if (Volatile.Read(ref active) == 0)
                return Task.CompletedTask;

            return _uiDispatcher.InvokeAsync(_ =>
            {
                lock (progressLock)
                {
                    if (active != 0)
                        onProgress(fraction);
                }
                return Task.CompletedTask;
            }, cancellationToken);
        }

        try
        {
            return await ExecuteAsync(token => asyncWork(ReportAsync, token), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (progressLock)
                Volatile.Write(ref active, 0);
        }
    }

    /// <summary>Runs synchronous background work, then awaits a UI continuation.</summary>
    public async Task Execute(
        Action<CancellationToken> backgroundWork,
        Func<CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        await Execute(backgroundWork, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(uiContinuation, cancellationToken).ConfigureAwait(false);
    }

    public async Task Execute<TResult>(
        Func<CancellationToken, TResult> backgroundWork,
        Func<TResult, CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        var result = await Execute(backgroundWork, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(
                uiCancellationToken => uiContinuation(result, uiCancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ExecuteAsync(
        Func<CancellationToken, Task> asyncWork,
        Func<CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        await ExecuteAsync(asyncWork, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(uiContinuation, cancellationToken).ConfigureAwait(false);
    }

    public async Task ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        Func<TResult, CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        var result = await ExecuteAsync(asyncWork, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(
                uiCancellationToken => uiContinuation(result, uiCancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Runs native async work and awaits an asynchronous UI continuation with its result.</summary>
    public Task ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        Func<TResult, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        return ExecuteAsync(asyncWork, (result, _) => uiContinuation(result), cancellationToken);
    }

    /// <summary>Runs native async work and passes its result to a synchronous UI continuation.</summary>
    public Task ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        Action<TResult> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        EnsureSynchronous(uiContinuation, nameof(uiContinuation), nameof(ExecuteAsync));
        return ExecuteAsync(asyncWork, (result, _) =>
        {
            uiContinuation(result);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Dispatches a synchronous action to the UI and returns a task that completes after it finishes.</summary>
    public Task ExecuteOnUIOnly(Action uiContinuation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        EnsureSynchronous(uiContinuation, nameof(uiContinuation), nameof(ExecuteOnUIOnlyAsync));
        return ExecuteOnUIOnlyAsync(_ =>
        {
            uiContinuation();
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Rejects asynchronous callbacks passed to the synchronous UI-only method.</summary>
    public Task ExecuteOnUIOnly(Func<Task> uiContinuation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        throw new ArgumentException("Use ExecuteOnUIOnlyAsync for asynchronous UI callbacks.", nameof(uiContinuation));
    }

    /// <summary>Dispatches a synchronous UI callback, discarding its result.</summary>
    public Task ExecuteOnUIOnly<TResult>(Func<TResult> uiContinuation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        if (IsAsyncResult(typeof(TResult)))
            throw new ArgumentException("Use ExecuteOnUIOnlyAsync for asynchronous UI callbacks.", nameof(uiContinuation));
        return ExecuteOnUIOnly(() => { _ = uiContinuation(); }, cancellationToken);
    }

    /// <summary>Dispatches and awaits an asynchronous UI-only callback.</summary>
    public Task ExecuteOnUIOnlyAsync(Func<Task> uiContinuation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        return ExecuteOnUIOnlyAsync(_ => uiContinuation(), cancellationToken);
    }

    /// <summary>Dispatches and awaits an asynchronous UI-only callback with its cancellation token.</summary>
    public async Task ExecuteOnUIOnlyAsync(Func<CancellationToken, Task> uiContinuation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uiContinuation);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(uiContinuation, cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureSynchronous(Delegate callback, string parameterName, string? asyncAlternative = null)
    {
        if (callback.GetInvocationList().Any(item =>
            Attribute.IsDefined(item.Method, typeof(AsyncStateMachineAttribute))))
            throw new ArgumentException(asyncAlternative is null
                ? "Callback must be synchronous."
                : $"Callback must be synchronous; use {asyncAlternative} for async callbacks.", parameterName);
    }

    private static bool IsAsyncResult(Type type) =>
        typeof(Task).IsAssignableFrom(type) ||
        type == typeof(ValueTask) ||
        (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>));
}
