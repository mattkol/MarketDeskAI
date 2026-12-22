namespace MarketDeskAI.Core.Abstractions;

public interface IUiDispatcher
{
    Task InvokeAsync(
        Func<CancellationToken, Task> callback,
        CancellationToken cancellationToken = default);
}
