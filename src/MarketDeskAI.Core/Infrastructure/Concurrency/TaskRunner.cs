using MarketDeskAI.Core.Abstractions;

namespace MarketDeskAI.Core.Infrastructure.Concurrency;

public sealed class TaskRunner
{
    private readonly IUiDispatcher _uiDispatcher;

    public TaskRunner(IUiDispatcher uiDispatcher)
    {
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
    }

    public Task RunSynchronousInBackgroundAsync(
        Action<CancellationToken> backgroundWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        return Task.Run(() => backgroundWork(cancellationToken), cancellationToken);
    }

    public Task<TResult> RunSynchronousInBackgroundWithResultAsync<TResult>(
        Func<CancellationToken, TResult> backgroundWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        return Task.Run(() => backgroundWork(cancellationToken), cancellationToken);
    }

    public Task RunAsync(
        Func<CancellationToken, Task> asyncWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        return ExecuteAsync(asyncWork, cancellationToken);
    }

    public Task<TResult> RunAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        return ExecuteAsync(asyncWork, cancellationToken);
    }

    public async Task RunSynchronousInBackgroundThenOnUiAsync(
        Action<CancellationToken> backgroundWork,
        Func<CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        await RunSynchronousInBackgroundAsync(backgroundWork, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(uiContinuation, cancellationToken).ConfigureAwait(false);
    }

    public async Task RunSynchronousInBackgroundWithResultThenOnUiAsync<TResult>(
        Func<CancellationToken, TResult> backgroundWork,
        Func<TResult, CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backgroundWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        var result = await RunSynchronousInBackgroundWithResultAsync(backgroundWork, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(
                uiCancellationToken => uiContinuation(result, uiCancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task RunAsyncThenOnUiAsync(
        Func<CancellationToken, Task> asyncWork,
        Func<CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        await RunAsync(asyncWork, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(uiContinuation, cancellationToken).ConfigureAwait(false);
    }

    public async Task RunAsyncWithResultThenOnUiAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        Func<TResult, CancellationToken, Task> uiContinuation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asyncWork);
        ArgumentNullException.ThrowIfNull(uiContinuation);

        var result = await RunAsync(asyncWork, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        await _uiDispatcher.InvokeAsync(
                uiCancellationToken => uiContinuation(result, uiCancellationToken),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task ExecuteAsync(
        Func<CancellationToken, Task> asyncWork,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var task = asyncWork(cancellationToken)
            ?? throw new InvalidOperationException("The asynchronous work delegate returned a null task.");
        await task.ConfigureAwait(false);
    }

    private static async Task<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, Task<TResult>> asyncWork,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var task = asyncWork(cancellationToken)
            ?? throw new InvalidOperationException("The asynchronous work delegate returned a null task.");
        return await task.ConfigureAwait(false);
    }
}
