using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using Microsoft.Data.Sqlite;

namespace MarketDeskAI.Tests;

public sealed class LocalWorkspaceTests
{
    [Fact]
    public async Task WatchlistChangesPersistAcrossInstancesAndKeepExchangeAndOrder()
    {
        using var fixture = new Fixture();
        var first = new WatchlistsPageViewModel(new LocalWorkspaceStore(fixture.DirectoryPath), TestTaskRunner.Create());
        await first.InitializeAsync();
        first.ListName = "Research";
        await first.CreateCommand.ExecuteAsync();
        first.Symbol = "abc";
        first.Exchange = "XNYS";
        await first.AddEntryCommand.ExecuteAsync();
        first.Exchange = "XLON";
        await first.AddEntryCommand.ExecuteAsync();
        first.SelectedEntry = first.Entries[1];
        await first.MoveUpCommand.ExecuteAsync();

        var reopened = new WatchlistsPageViewModel(new LocalWorkspaceStore(fixture.DirectoryPath), TestTaskRunner.Create());
        await reopened.InitializeAsync();
        Assert.Equal("Research", reopened.SelectedList?.Name);
        Assert.Equal(new[] { "XLON", "XNYS" }, reopened.Entries.Select(entry => entry.Exchange));
        Assert.All(reopened.Entries, entry => Assert.Equal("ABC", entry.Symbol));

        reopened.SelectedEntry = reopened.Entries[0];
        await reopened.DeleteEntryCommand.ExecuteAsync();
        reopened.ListName = "Renamed";
        await reopened.RenameCommand.ExecuteAsync();
        var stored = await new LocalWorkspaceStore(fixture.DirectoryPath).ReadAsync();
        Assert.Equal("Renamed", Assert.Single(stored.Watchlists).Name);
        Assert.Equal("XNYS", Assert.Single(stored.Watchlists[0].Entries).Exchange);
    }

    [Fact]
    public async Task ConcurrentUpdatesDoNotOverwriteOtherUpdates()
    {
        using var fixture = new Fixture();
        var stores = Enumerable.Range(0, 8).Select(_ => new LocalWorkspaceStore(fixture.DirectoryPath)).ToArray();
        await Task.WhenAll(stores.Select(store => store.UpdateAsync(state => state with
        {
            Watchlists = [.. state.Watchlists, new Watchlist(Guid.NewGuid(), "List", [])]
        })));
        Assert.Equal(8, (await stores[0].ReadAsync()).Watchlists.Count);
    }

    [Fact]
    public async Task UnknownDatabaseIsNotModified()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.DirectoryPath);
        var path = Path.Combine(fixture.DirectoryPath, "local-workspace.db");
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unrelated (value TEXT); INSERT INTO unrelated VALUES ('keep');";
            command.ExecuteNonQuery();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => new LocalWorkspaceStore(fixture.DirectoryPath).ReadAsync());
        using var check = new SqliteConnection($"Data Source={path};Pooling=False");
        check.Open();
        using var query = check.CreateCommand();
        query.CommandText = "SELECT value FROM unrelated;";
        Assert.Equal("keep", query.ExecuteScalar());
    }

    [Fact]
    public async Task CancelledUpdateDoesNotChangeStoredData()
    {
        using var fixture = new Fixture();
        var store = new LocalWorkspaceStore(fixture.DirectoryPath);
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.UpdateAsync(state =>
        {
            cancellation.Cancel();
            return state with { Watchlists = [new Watchlist(Guid.NewGuid(), "Discard", [])] };
        }, cancellation.Token));
        Assert.Empty((await store.ReadAsync()).Watchlists);
    }

    private sealed class Fixture : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        public void Dispose()
        {
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
