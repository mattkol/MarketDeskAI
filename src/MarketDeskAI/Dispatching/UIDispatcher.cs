using System.Windows.Threading;
using MarketDeskAI.Core.Abstractions;

namespace MarketDeskAI.Dispatching;

public sealed class UIDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;

    public UIDispatcher(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    public async Task InvokeAsync(
        Func<CancellationToken, Task> callback,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        cancellationToken.ThrowIfCancellationRequested();

        var operation = _dispatcher.InvokeAsync(
            () => callback(cancellationToken)
                ?? throw new InvalidOperationException("The UI callback returned a null task."),
            DispatcherPriority.Normal,
            cancellationToken);
        var callbackTask = await operation.Task.ConfigureAwait(false);
        await callbackTask.ConfigureAwait(false);
    }
}
