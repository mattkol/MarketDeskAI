using System.Globalization;
using System.Text.Json;
using MarketDeskAI.Services.Abstractions;
using Microsoft.Data.Sqlite;

namespace MarketDeskAI.Services.MarketData;

public sealed class RequestBudget : IRequestBudget
{
    public const int MonthlyLimit = 100;
    public int Limit => MonthlyLimit;
    private readonly string _path;
    private readonly MarketDatabase _database;
    private readonly TimeProvider _clock;

    public RequestBudget(string? path = null, TimeProvider? clock = null)
    {
        _path = path ?? Path.Combine(MarketDatabase.DefaultDirectory, "request-budget.json");
        _database = new MarketDatabase(path is null
            ? MarketDatabase.DatabasePath(MarketDatabase.DefaultDirectory)
            : Path.GetFullPath(path) + ".sqlite");
        _clock = clock ?? TimeProvider.System;
    }

    public Task<int> GetUsedAsync(CancellationToken cancellationToken = default) =>
        _database.ExecuteAsync((connection, transaction, token) => Read(connection, transaction, token).Used, cancellationToken);

    public Task ReserveAsync(CancellationToken cancellationToken) =>
        _database.ExecuteAsync((connection, transaction, token) =>
        {
            var ledger = Read(connection, transaction, token);
            if (ledger.Used >= MonthlyLimit)
                throw new MarketDataException(MarketDataError.QuotaExhausted, "The local monthly request budget is exhausted. Check the provider dashboard before continuing.");

            token.ThrowIfCancellationRequested();
            using var command = MarketDatabase.Command(connection, transaction,
                "UPDATE request_budget SET month = $month, used = $used WHERE id = 1;");
            command.Parameters.AddWithValue("$month", ledger.Month);
            command.Parameters.AddWithValue("$used", ledger.Used + 1);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidDataException("The request budget ledger is invalid.");
            return true;
        }, cancellationToken);

    private Ledger Read(SqliteConnection connection, SqliteTransaction transaction, CancellationToken token)
    {
        var month = _clock.GetUtcNow().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        bool initialized;
        using (var state = MarketDatabase.Command(connection, transaction,
            "SELECT value FROM metadata WHERE key = 'budget_initialized';"))
        using (var stateReader = state.ExecuteReader())
        {
            if (!stateReader.Read() || stateReader.GetFieldType(0) != typeof(long) ||
                stateReader.GetInt64(0) is < 0 or > 1)
                throw new InvalidDataException("The request budget ledger is invalid.");
            initialized = stateReader.GetInt64(0) == 1;
            if (stateReader.Read()) throw new InvalidDataException("The request budget ledger is invalid.");
        }
        Ledger? ledger;
        using (var command = MarketDatabase.Command(connection, transaction, "SELECT id, month, used FROM request_budget;"))
        using (var reader = command.ExecuteReader())
        {
            ledger = null;
            if (reader.Read())
            {
                if (reader.GetFieldType(0) != typeof(long) || reader.GetInt64(0) != 1 ||
                    reader.GetFieldType(1) != typeof(string) || reader.GetFieldType(2) != typeof(long) ||
                    reader.GetInt64(2) is < 0 or > MonthlyLimit)
                    throw new InvalidDataException("The request budget ledger is invalid.");
                ledger = new Ledger(reader.GetString(1), (int)reader.GetInt64(2));
                if (reader.Read()) throw new InvalidDataException("The request budget ledger is invalid.");
            }
        }

        if ((ledger is null) == initialized)
            throw new InvalidDataException("The request budget ledger is invalid.");

        if (ledger is null)
        {
            token.ThrowIfCancellationRequested();
            FileStream? stream;
            try { stream = File.OpenRead(_path); }
            catch (FileNotFoundException) { stream = null; }
            catch (DirectoryNotFoundException) { stream = null; }
            if (stream is not null)
            {
                using var legacyStream = stream;
                using var legacy = JsonDocument.Parse(stream);
                if (legacy.RootElement.ValueKind != JsonValueKind.Object ||
                    !legacy.RootElement.TryGetProperty("Month", out var legacyMonth) || legacyMonth.ValueKind != JsonValueKind.String ||
                    !legacy.RootElement.TryGetProperty("Used", out var legacyUsed) || legacyUsed.ValueKind != JsonValueKind.Number || !legacyUsed.TryGetInt32(out var used))
                    throw new InvalidDataException("The request budget ledger is invalid.");
                ledger = new Ledger(legacyMonth.GetString()!, used);
            }
            else ledger = new Ledger(month, 0);
            Validate(ledger, month);
            token.ThrowIfCancellationRequested();
            using var insert = MarketDatabase.Command(connection, transaction,
                "INSERT INTO request_budget (id, month, used) VALUES (1, $month, $used);");
            insert.Parameters.AddWithValue("$month", ledger.Month);
            insert.Parameters.AddWithValue("$used", ledger.Used);
            insert.ExecuteNonQuery();
            using var markInitialized = MarketDatabase.Command(connection, transaction,
                "UPDATE metadata SET value = 1 WHERE key = 'budget_initialized';");
            if (markInitialized.ExecuteNonQuery() != 1)
                throw new InvalidDataException("The request budget ledger is invalid.");
        }

        Validate(ledger, month);
        return ledger.Month == month ? ledger : new Ledger(month, 0);
    }

    private static void Validate(Ledger ledger, string month)
    {
        if (!DateTime.TryParseExact(ledger.Month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            string.CompareOrdinal(ledger.Month, month) > 0 || ledger.Used < 0 || ledger.Used > MonthlyLimit)
            throw new InvalidDataException("The request budget ledger is invalid.");
    }

    private sealed record Ledger(string Month, int Used);
}
