using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using Microsoft.Data.Sqlite;

namespace MarketDeskAI.Tests;

public sealed class SqliteMarketPersistenceTests
{
    [Fact]
    public async Task CachePersistsAcrossInstancesAndSeparatesSourcesAndKeys()
    {
        using var fixture = new Fixture();
        var client = new FakeClient();
        var first = fixture.Service(client);
        Assert.Equal("Live", (await first.GetTickerAsync(false, "demo", false, default)).Data.Name);
        Assert.Contains("synthetic", (await first.GetTickerAsync(true, "DEMO", false, default)).Data.Name);
        Assert.Equal("Live", (await first.GetTickerAsync(false, "other", false, default)).Data.Name);
        var second = fixture.Service(client);
        Assert.Equal("Live", (await second.GetTickerAsync(false, " DEMO ", false, default)).Data.Name);
        Assert.Equal(2, client.Calls);
    }

    [Fact]
    public async Task CacheRefreshUpdatesAndRemovedEntryIsFetchedAgain()
    {
        using var fixture = new Fixture();
        var client = new FakeClient();
        var service = fixture.Service(client);
        Assert.Equal("Live", (await service.GetTickerAsync(false, "abc", false, default)).Data.Name);
        await service.GetTickerAsync(false, "abc", false, default);
        client.Name = "Updated";
        await service.GetTickerAsync(false, "abc", true, default);
        Assert.Equal(2, client.Calls);
        Assert.Equal("Updated", (await service.GetTickerAsync(false, "abc", false, default)).Data.Name);
        using (var connection = Open(fixture.CacheDatabase))
            Execute(connection, "DELETE FROM cache_entries;");
        client.Name = "After deletion";
        Assert.Equal("After deletion", (await service.GetTickerAsync(false, "abc", false, default)).Data.Name);
        Assert.Equal(3, client.Calls);
    }

    [Fact]
    public async Task LegacyCacheIsImportedOnceAndBackupIsLeftIntact()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.CacheDirectory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Marketstack v2|ticker|ABC")));
        var path = Path.Combine(fixture.CacheDirectory, hash + ".json");
        var timestamp = DateTimeOffset.UtcNow.AddDays(-2);
        var json = JsonSerializer.Serialize(new { Data = new Ticker("ABC", "Legacy"), RetrievedAt = timestamp });
        await File.WriteAllTextAsync(path, json);
        var client = new FakeClient();
        var result = await fixture.Service(client).GetTickerAsync(false, "abc", false, default);
        Assert.Equal("Legacy", result.Data.Name);
        Assert.True(result.IsStale);
        Assert.Equal(timestamp, result.RetrievedAt);
        Assert.Equal(json, await File.ReadAllTextAsync(path));
        await File.WriteAllTextAsync(path, "invalid");
        Assert.Equal("Legacy", (await fixture.Service(client).GetTickerAsync(false, "abc", false, default)).Data.Name);
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task InvalidLegacyAndDatabaseCacheDoNotTriggerLiveRequests()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.CacheDirectory);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Marketstack v2|ticker|ABC")));
        var path = Path.Combine(fixture.CacheDirectory, hash + ".json");
        await File.WriteAllTextAsync(path, """{"Data":null,"RetrievedAt":"2026-01-01T00:00:00Z"}""");
        var client = new FakeClient();
        var service = fixture.Service(client);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetTickerAsync(false, "abc", false, default));
        Assert.Equal(0, client.Calls);
        await service.GetTickerAsync(false, "abc", true, default);
        using (var connection = Open(fixture.CacheDatabase))
            Execute(connection, "UPDATE cache_entries SET payload = 'null';");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.GetTickerAsync(false, "abc", false, default));
        Assert.Equal(1, client.Calls);
    }

    [Fact]
    public async Task CorruptSearchCacheReportsLocalStorageFailureWithoutRequestingProvider()
    {
        using var fixture = new Fixture();
        var client = new FakeClient();
        var service = fixture.Service(client);
        await service.SearchAsync(true, "MSFT", 0, false, default);
        using (var connection = Open(fixture.CacheDatabase))
            Execute(connection, "UPDATE cache_entries SET payload = 'null';");
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, new RequestBudget(fixture.Ledger), TestTaskRunner.Create()) { Query = "MSFT" };

        await viewModel.SearchCommand.ExecuteAsync();

        Assert.StartsWith("Search failed: Local data or credential storage could not be accessed.", viewModel.Status);
        Assert.DoesNotContain("Marketstack returned an invalid response", viewModel.Status);
        Assert.Equal(0, client.Calls);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"Items":null,"Offset":0,"Count":1,"Total":1}""")]
    public async Task CorruptCatalogCacheIsReportedWithoutRequestingProvider(string payload)
    {
        using var fixture = new Fixture();
        var client = new FakeClient();
        var service = fixture.Service(client);
        await service.SearchAsync(true, "", 0, false, default);
        using (var connection = Open(fixture.CacheDatabase))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE cache_entries SET payload = $payload;";
            command.Parameters.AddWithValue("$payload", payload);
            command.ExecuteNonQuery();
        }
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var budget = new RequestBudget(fixture.Ledger);
        var viewModel = new TickerSearchPageViewModel(service, settings, budget, TestTaskRunner.Create());

        await viewModel.InitializeCatalogAsync();

        Assert.Empty(viewModel.Results);
        Assert.Contains("could not be read from local storage", viewModel.SearchStatus);
        Assert.Equal(0, client.Calls);
        Assert.Equal(0, await budget.GetUsedAsync());
    }

    [Theory]
    [InlineData("PRAGMA user_version = 99;")]
    [InlineData("CREATE TABLE unrelated (id INTEGER);")]
    [InlineData("CREATE TABLE cache_entries (source TEXT); PRAGMA user_version = 1;")]
    public async Task UnsupportedSchemasFailClosed(string sql)
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.CacheDirectory);
        using (var connection = Open(fixture.CacheDatabase)) Execute(connection, sql);
        var client = new FakeClient();
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Service(client).GetTickerAsync(false, "abc", false, default));
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task BudgetMigratesOncePersistsAndResetsInUtcMonth()
    {
        using var fixture = new Fixture();
        var clock = new TestClock { Now = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero) };
        const string original = """{"Month":"2026-12","Used":7}""";
        await File.WriteAllTextAsync(fixture.Ledger, original);
        var first = new RequestBudget(fixture.Ledger, clock);
        Assert.Equal(7, await first.GetUsedAsync());
        await first.ReserveAsync(default);
        Assert.Equal(original, await File.ReadAllTextAsync(fixture.Ledger));
        await File.WriteAllTextAsync(fixture.Ledger, """{"Month":"2026-12","Used":1}""");
        var second = new RequestBudget(fixture.Ledger, clock);
        Assert.Equal(8, await second.GetUsedAsync());
        clock.Now = clock.Now.AddMonths(1);
        Assert.Equal(0, await second.GetUsedAsync());
        await second.ReserveAsync(default);
        Assert.Equal(1, await first.GetUsedAsync());
    }

    [Fact]
    public async Task MissingMigratedBudgetDoesNotReimportAnOutdatedBackup()
    {
        using var fixture = new Fixture();
        var clock = new TestClock { Now = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero) };
        await File.WriteAllTextAsync(fixture.Ledger, """{"Month":"2026-12","Used":7}""");
        var budget = new RequestBudget(fixture.Ledger, clock);
        await budget.ReserveAsync(default);
        using (var connection = Open(fixture.Ledger + ".sqlite"))
            Execute(connection, "DELETE FROM request_budget;");
        await Assert.ThrowsAsync<InvalidDataException>(() => budget.ReserveAsync(default));
        await Assert.ThrowsAsync<InvalidDataException>(() => budget.GetUsedAsync());
    }

    [Fact]
    public async Task ConcurrentMigrationImportsBudgetOnlyOnce()
    {
        using var fixture = new Fixture();
        var clock = new TestClock { Now = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero) };
        await File.WriteAllTextAsync(fixture.Ledger, """{"Month":"2026-12","Used":7}""");
        var first = new RequestBudget(fixture.Ledger, clock);
        var second = new RequestBudget(fixture.Ledger, clock);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? first : second).ReserveAsync(default)));
        Assert.Equal(27, await first.GetUsedAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StorageErrorsAreReportedInTheViewModel(bool invalidSchema)
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.CacheDirectory);
        if (invalidSchema)
        {
            using var connection = Open(fixture.CacheDatabase);
            Execute(connection, "PRAGMA user_version = 99;");
        }
        else await File.WriteAllTextAsync(fixture.CacheDatabase, "not a database");
        await File.WriteAllTextAsync(fixture.Ledger, """{"Month":"invalid","Used":1}""");
        var service = fixture.Service(new FakeClient());
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, new RequestBudget(fixture.Ledger), TestTaskRunner.Create());
        await viewModel.SearchCommand.ExecuteAsync();
        Assert.Contains("Local data or credential storage could not be accessed", viewModel.Status);
        Assert.Contains("Request ledger unavailable", viewModel.BudgetStatus);
    }

    [Theory]
    [InlineData("""{"Month":"2026-12"}""")]
    [InlineData("""{"Month":"2027-01","Used":1}""")]
    [InlineData("""{"Month":"2026-12","Used":101}""")]
    [InlineData("""{"Month":"invalid","Used":1}""")]
    public async Task InvalidLegacyBudgetNeverResetsOrReserves(string json)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.Ledger, json);
        var clock = new TestClock { Now = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero) };
        var budget = new RequestBudget(fixture.Ledger, clock);
        await Assert.ThrowsAsync<InvalidDataException>(() => budget.ReserveAsync(default));
        await Assert.ThrowsAsync<InvalidDataException>(() => budget.GetUsedAsync());
        Assert.Equal(json, await File.ReadAllTextAsync(fixture.Ledger));
    }

    [Fact]
    public async Task ConcurrentBudgetsCannotLoseReservationsOrExceedLimit()
    {
        using var fixture = new Fixture();
        var first = new RequestBudget(fixture.Ledger);
        var second = new RequestBudget(fixture.Ledger);
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => (i % 2 == 0 ? first : second).ReserveAsync(default)));
        Assert.Equal(30, await new RequestBudget(fixture.Ledger).GetUsedAsync());
        for (var i = 30; i < RequestBudget.MonthlyLimit; i++) await first.ReserveAsync(default);
        var error = await Assert.ThrowsAsync<MarketDataException>(() => second.ReserveAsync(default));
        Assert.Equal(MarketDataError.QuotaExhausted, error.Error);
        Assert.Equal(100, await first.GetUsedAsync());
    }

    [Fact]
    public async Task CancellationWhileDatabaseIsLockedDoesNotReserve()
    {
        using var fixture = new Fixture();
        var budget = new RequestBudget(fixture.Ledger);
        Assert.Equal(0, await budget.GetUsedAsync());
        using var connection = Open(fixture.Ledger + ".sqlite");
        using var transaction = connection.BeginTransaction(deferred: false);
        using var cancellation = new CancellationTokenSource();
        var pending = budget.ReserveAsync(cancellation.Token);
        await Task.Delay(150);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(4)));
        transaction.Rollback();
        Assert.Equal(0, await budget.GetUsedAsync());
    }

    [Fact]
    public async Task AlreadyCancelledCacheDoesNotFetchOrCreateDatabase()
    {
        using var fixture = new Fixture();
        var client = new FakeClient();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Service(client).GetTickerAsync(false, "ABC", false, cancellation.Token));
        Assert.Equal(0, client.Calls);
        Assert.False(File.Exists(fixture.CacheDatabase));
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        public string CacheDirectory => Path.Combine(_directory, "cache");
        public string CacheDatabase => Path.Combine(CacheDirectory, "market-data.db");
        public string Ledger => Path.Combine(_directory, "budget.json");
        public Fixture() => Directory.CreateDirectory(_directory);
        public MarketDataService Service(FakeClient client) => new(client, new SampleMarketDataClient(), CacheDirectory);
        public void Dispose() => Directory.Delete(_directory, true);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeClient : IMarketDataClient
    {
        public int Calls { get; private set; }
        public string Name { get; set; } = "Live";
        public Task<Ticker> GetTickerAsync(string symbol, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(new Ticker(symbol, Name));
        }
        public Task<MarketPage<Ticker>> SearchAsync(string query, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MarketPage<EodBar>> GetHistoryAsync(string symbol, string? exchange, DateOnly from, DateOnly to, int offset, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
