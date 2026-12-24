using System.Text.Json;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;
using Microsoft.Data.Sqlite;

namespace MarketDeskAI.Services.MarketData;

public sealed class LocalWorkspaceStore(string? directory = null) : ILocalWorkspaceStore
{
    private readonly string _path = Path.Combine(directory ?? MarketDatabase.DefaultDirectory, "local-workspace.db");

    public Task<LocalWorkspace> ReadAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(null, cancellationToken);

    public Task<LocalWorkspace> UpdateAsync(Func<LocalWorkspace, LocalWorkspace> update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        return ExecuteAsync(update, cancellationToken);
    }

    private Task<LocalWorkspace> ExecuteAsync(Func<LocalWorkspace, LocalWorkspace>? update, CancellationToken token) =>
        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = _path,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false,
                    DefaultTimeout = 5
                };
                using var connection = new SqliteConnection(builder.ToString());
                connection.Open();
                using var transaction = connection.BeginTransaction(deferred: false);
                Initialize(connection, transaction);

                LocalWorkspace state;
                using (var read = connection.CreateCommand())
                {
                    read.Transaction = transaction;
                    read.CommandText = "SELECT payload FROM workspace_state WHERE id = 1;";
                    var value = read.ExecuteScalar();
                    state = value is null
                        ? LocalWorkspace.Empty()
                        : JsonSerializer.Deserialize<LocalWorkspace>(value as string
                            ?? throw new InvalidDataException("Local workspace data is invalid."))
                            ?? throw new InvalidDataException("Local workspace data is invalid.");
                }
                Validate(state);
                if (update is not null)
                {
                    state = update(state) ?? throw new InvalidOperationException("The workspace update returned no state.");
                    Validate(state);
                    token.ThrowIfCancellationRequested();
                    using var write = connection.CreateCommand();
                    write.Transaction = transaction;
                    write.CommandText = """
                        INSERT INTO workspace_state (id, payload) VALUES (1, $payload)
                        ON CONFLICT(id) DO UPDATE SET payload = excluded.payload;
                        """;
                    write.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(state));
                    write.ExecuteNonQuery();
                }
                token.ThrowIfCancellationRequested();
                transaction.Commit();
                return state;
            }
            catch (SqliteException exception)
            {
                throw new IOException("The local workspace database could not be accessed.", exception);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The local workspace data is invalid.", exception);
            }
        }, token);

    private static void Initialize(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var versionCommand = connection.CreateCommand();
        versionCommand.Transaction = transaction;
        versionCommand.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt64(versionCommand.ExecuteScalar());
        if (version == 0)
        {
            using var objects = connection.CreateCommand();
            objects.Transaction = transaction;
            objects.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%';";
            if (Convert.ToInt64(objects.ExecuteScalar()) != 0)
                throw new InvalidDataException("The local workspace database has an unrecognized schema.");
            using var schema = connection.CreateCommand();
            schema.Transaction = transaction;
            schema.CommandText = """
                CREATE TABLE workspace_state (
                    id INTEGER PRIMARY KEY CHECK(id = 1),
                    payload TEXT NOT NULL
                );
                PRAGMA user_version = 1;
                """;
            schema.ExecuteNonQuery();
        }
        else if (version != 1)
            throw new InvalidDataException("The local workspace database has an unsupported schema version.");

        using var columns = connection.CreateCommand();
        columns.Transaction = transaction;
        columns.CommandText = "PRAGMA table_info(workspace_state);";
        using var reader = columns.ExecuteReader();
        var actual = new List<(string, string, long)>();
        while (reader.Read())
            actual.Add((reader.GetString(1), reader.GetString(2), reader.GetInt64(5)));
        if (!actual.SequenceEqual(new[] { ("id", "INTEGER", 1L), ("payload", "TEXT", 0L) }))
            throw new InvalidDataException("The local workspace database has an invalid schema.");
    }

    private static void Validate(LocalWorkspace state)
    {
        if (state.Watchlists is null || state.Holdings is null || state.Alerts is null ||
            state.Watchlists.Any(list => list is null || list.Id == Guid.Empty || string.IsNullOrWhiteSpace(list.Name) ||
                list.Name.Length > 100 || list.Entries is null ||
                list.Entries.Any(entry => entry is null || !ValidSymbol(entry.Symbol) || !ValidExchange(entry.Exchange))) ||
            state.Watchlists.Select(list => list.Id).Distinct().Count() != state.Watchlists.Count ||
            state.Holdings.Any(holding => holding is null || holding.Id == Guid.Empty || !ValidSymbol(holding.Symbol) ||
                !ValidExchange(holding.Exchange) || holding.Quantity <= 0 || holding.Quantity > 1_000_000_000 ||
                holding.CostPerUnit < 0 || holding.CostPerUnit > 1_000_000_000 || holding.Currency is null ||
                holding.Currency.Length != 3 || holding.Currency.Any(character => character is < 'A' or > 'Z')) ||
            state.Holdings.Select(holding => holding.Id).Distinct().Count() != state.Holdings.Count ||
            state.Alerts.Any(alert => alert is null || alert.Id == Guid.Empty || !ValidSymbol(alert.Symbol) ||
                !ValidExchange(alert.Exchange) || !Enum.IsDefined(alert.Condition) ||
                (alert.ExpectedCurrency is not null && (alert.ExpectedCurrency.Length != 3 ||
                    alert.ExpectedCurrency.Any(character => character is < 'A' or > 'Z')))) ||
            state.Alerts.Select(alert => alert.Id).Distinct().Count() != state.Alerts.Count)
            throw new InvalidDataException("The local workspace data is invalid.");
    }

    private static bool ValidSymbol(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 30;
    private static bool ValidExchange(string? value) => value is null || !string.IsNullOrWhiteSpace(value) && value.Length <= 30;
}
