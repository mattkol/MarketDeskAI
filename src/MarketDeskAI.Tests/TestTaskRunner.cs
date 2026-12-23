using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.Concurrency;

namespace MarketDeskAI.Tests;

internal static class TestTaskRunner
{
    public static TaskRunner Create() => new(new InlineDispatcher());

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public Task InvokeAsync(Func<CancellationToken, Task> callback, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return callback(cancellationToken);
        }
    }
}
