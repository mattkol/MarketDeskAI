using System.Text.Json;
using System.Globalization;

namespace MarketDeskAI.Core.Infrastructure.MarketData;

public sealed class RequestBudget
{
    public const int MonthlyLimit = 100;
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _clock;

    public RequestBudget(string? path = null, TimeProvider? clock = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarketDeskAI", "request-budget.json");
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<int> GetUsedAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var fileLock = await AcquireLockAsync(cancellationToken);
            return (await ReadAsync(cancellationToken)).Used;
        }
        finally { _gate.Release(); }
    }

    public async Task ReserveAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var fileLock = await AcquireLockAsync(cancellationToken);
            var ledger = await ReadAsync(cancellationToken);
            if (ledger.Used >= MonthlyLimit)
                throw new MarketDataException(MarketDataError.QuotaExhausted, "The local monthly request budget is exhausted. Check the provider dashboard before continuing.");

            var directory = Path.GetDirectoryName(_path) ?? throw new InvalidOperationException("The budget path must include a directory.");
            Directory.CreateDirectory(directory);
            var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(ledger with { Used = ledger.Used + 1 }), cancellationToken);
                File.Move(temporary, _path, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
        finally { _gate.Release(); }
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_path) ?? throw new InvalidOperationException("The budget path must include a directory.");
        Directory.CreateDirectory(directory);
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 50) { await Task.Delay(100, cancellationToken); }
        }
    }

    private async Task<Ledger> ReadAsync(CancellationToken cancellationToken)
    {
        var month = _clock.GetUtcNow().ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        if (!File.Exists(_path)) return new Ledger(month, 0);
        var ledger = JsonSerializer.Deserialize<Ledger>(await File.ReadAllTextAsync(_path, cancellationToken))
            ?? throw new InvalidDataException("The request budget ledger is invalid.");
        if (!DateTime.TryParseExact(ledger.Month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            string.CompareOrdinal(ledger.Month, month) > 0 || ledger.Used < 0 || ledger.Used > MonthlyLimit)
            throw new InvalidDataException("The request budget ledger is invalid.");
        return ledger.Month == month ? ledger : new Ledger(month, 0);
    }

    private sealed record Ledger(string Month, int Used);
}
