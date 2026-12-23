using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace MarketDeskAI.Services.MarketData;

internal sealed class MarketDatabase(string path)
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
    internal static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MarketDeskAI");
    internal static string DatabasePath(string directory) => Path.Combine(directory, "market-data.db");

    internal Task<T> ExecuteAsync<T>(Func<SqliteConnection, SqliteTransaction, CancellationToken, T> operation, CancellationToken token) =>
        Task.Run(() => Execute(operation, token), token);

    private T Execute<T>(Func<SqliteConnection, SqliteTransaction, CancellationToken, T> operation, CancellationToken token)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("The database path must include a directory.");
                Directory.CreateDirectory(directory);
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false,
                    DefaultTimeout = 1
                };
                using var connection = new SqliteConnection(builder.ToString());
                connection.Open();
                using var transaction = connection.BeginTransaction(deferred: false);
                Initialize(connection, transaction);
                var result = operation(connection, transaction, token);
                token.ThrowIfCancellationRequested();
                transaction.Commit();
                return result;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && timer.Elapsed < LockTimeout)
            {
                if (token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(100)))
                    token.ThrowIfCancellationRequested();
            }
            catch (SqliteException ex)
            {
                throw new IOException("The market database could not be accessed.", ex);
            }
        }
    }

    private static void Initialize(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var versionCommand = Command(connection, transaction, "PRAGMA user_version;");
        var version = Convert.ToInt64(versionCommand.ExecuteScalar());
        if (version == 0)
        {
            using var objects = Command(connection, transaction,
                "SELECT COUNT(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%';");
            if (Convert.ToInt64(objects.ExecuteScalar()) != 0)
                throw new InvalidDataException("The market database has an unrecognized schema.");
            using var create = Command(connection, transaction, """
                CREATE TABLE cache_entries (
                    source TEXT NOT NULL,
                    cache_key TEXT NOT NULL,
                    payload TEXT NOT NULL,
                    retrieved_at TEXT NOT NULL,
                    PRIMARY KEY (source, cache_key)
                );
                CREATE TABLE request_budget (
                    id INTEGER NOT NULL PRIMARY KEY CHECK (id = 1),
                    month TEXT NOT NULL,
                    used INTEGER NOT NULL CHECK (used BETWEEN 0 AND 100)
                );
                CREATE TABLE metadata (
                    key TEXT NOT NULL PRIMARY KEY,
                    value INTEGER NOT NULL
                );
                INSERT INTO metadata (key, value) VALUES ('budget_initialized', 0);
                PRAGMA user_version = 1;
                """);
            create.ExecuteNonQuery();
        }
        else if (version != 1)
            throw new InvalidDataException("The market database has an unsupported schema version.");

        ValidateColumns(connection, transaction, "cache_entries",
            [("source", "TEXT", 1), ("cache_key", "TEXT", 2), ("payload", "TEXT", 0), ("retrieved_at", "TEXT", 0)]);
        ValidateColumns(connection, transaction, "request_budget",
            [("id", "INTEGER", 1), ("month", "TEXT", 0), ("used", "INTEGER", 0)]);
        ValidateColumns(connection, transaction, "metadata",
            [("key", "TEXT", 1), ("value", "INTEGER", 0)]);
    }

    private static void ValidateColumns(SqliteConnection connection, SqliteTransaction transaction, string table, (string Name, string Type, long PrimaryKey)[] expected)
    {
        using var command = Command(connection, transaction, $"PRAGMA table_info({table});");
        using var reader = command.ExecuteReader();
        var columns = new List<(string, string, long)>();
        while (reader.Read())
        {
            if (reader.GetInt64(3) != 1)
                throw new InvalidDataException("The market database has an invalid schema.");
            columns.Add((reader.GetString(1), reader.GetString(2), reader.GetInt64(5)));
        }
        if (!columns.SequenceEqual(expected))
            throw new InvalidDataException("The market database has an invalid schema.");
    }

    internal static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }
}
