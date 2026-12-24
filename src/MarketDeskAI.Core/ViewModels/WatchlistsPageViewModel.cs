using System.Collections.ObjectModel;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class WatchlistsPageViewModel : PageViewModel
{
    private readonly ILocalWorkspaceStore _store;
    private readonly TaskRunner _taskRunner;
    private Watchlist? _selectedList;
    private WatchlistEntry? _selectedEntry;
    private string _listName = "";
    private string _symbol = "";
    private string _exchange = "";
    private string _status = "Watchlists are stored locally. No market data is requested.";
    private bool _isBusy;
    private bool _loaded;

    public WatchlistsPageViewModel(ILocalWorkspaceStore store, TaskRunner taskRunner)
        : base(PageCatalog.All.Single(page => page.Id == "watchlists"))
    {
        _store = store;
        _taskRunner = taskRunner;
        LoadCommand = new AsyncRelayCommand(LoadAsync);
        CreateCommand = new AsyncRelayCommand(CreateAsync);
        RenameCommand = new AsyncRelayCommand(RenameAsync);
        DeleteListCommand = new AsyncRelayCommand(DeleteListAsync);
        AddEntryCommand = new AsyncRelayCommand(AddEntryAsync);
        DeleteEntryCommand = new AsyncRelayCommand(DeleteEntryAsync);
        MoveUpCommand = new AsyncRelayCommand(() => MoveEntryAsync(-1));
        MoveDownCommand = new AsyncRelayCommand(() => MoveEntryAsync(1));
    }

    public ObservableCollection<Watchlist> Lists { get; } = [];
    public ObservableCollection<WatchlistEntry> Entries { get; } = [];
    public Watchlist? SelectedList
    {
        get => _selectedList;
        set
        {
            if (!SetProperty(ref _selectedList, value)) return;
            Entries.Clear();
            if (value is not null)
                foreach (var entry in value.Entries) Entries.Add(entry);
            SelectedEntry = null;
            if (value is not null) ListName = value.Name;
        }
    }
    public WatchlistEntry? SelectedEntry { get => _selectedEntry; set => SetProperty(ref _selectedEntry, value); }
    public string ListName { get => _listName; set => SetProperty(ref _listName, value); }
    public string Symbol { get => _symbol; set => SetProperty(ref _symbol, value); }
    public string Exchange { get => _exchange; set => SetProperty(ref _exchange, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand CreateCommand { get; }
    public AsyncRelayCommand RenameCommand { get; }
    public AsyncRelayCommand DeleteListCommand { get; }
    public AsyncRelayCommand AddEntryCommand { get; }
    public AsyncRelayCommand DeleteEntryCommand { get; }
    public AsyncRelayCommand MoveUpCommand { get; }
    public AsyncRelayCommand MoveDownCommand { get; }

    public Task InitializeAsync() => _loaded ? Task.CompletedTask : LoadAsync();

    #region TaskRunner work and UI continuations

    private Task<LocalWorkspace> ReadWorkAsync(CancellationToken token) => _store.ReadAsync(token);
    private Task<LocalWorkspace> UpdateWorkAsync(Func<LocalWorkspace, LocalWorkspace> update, CancellationToken token) =>
        _store.UpdateAsync(update, token);

    private void ApplyOnUi(LocalWorkspace workspace, Guid? selectedId, string message)
    {
        Lists.Clear();
        foreach (var list in workspace.Watchlists) Lists.Add(list);
        SelectedList = Lists.FirstOrDefault(list => list.Id == selectedId) ?? Lists.FirstOrDefault();
        _loaded = true;
        Status = message;
    }

    #endregion

    #region TaskRunner calls

    private Task LoadAsync() => RunAsync(ReadWorkAsync, SelectedList?.Id, "Local watchlists loaded.");

    private Task CreateAsync()
    {
        var name = ListName.Trim();
        if (name.Length is 0 or > 100) return Invalid("Enter a watchlist name of up to 100 characters.");
        var list = new Watchlist(Guid.NewGuid(), name, []);
        return RunAsync(token => UpdateWorkAsync(state => state with
        {
            Watchlists = [.. state.Watchlists, list]
        }, token), list.Id, "Watchlist created locally.");
    }

    private Task RenameAsync()
    {
        var id = SelectedList?.Id;
        var name = ListName.Trim();
        if (id is null || name.Length is 0 or > 100) return Invalid("Select a list and enter a name of up to 100 characters.");
        return UpdateListAsync(id.Value, list => list with { Name = name }, "Watchlist renamed.");
    }

    private Task DeleteListAsync()
    {
        var id = SelectedList?.Id;
        if (id is null) return Invalid("Select a watchlist to remove.");
        return RunAsync(token => UpdateWorkAsync(state => state with
        {
            Watchlists = state.Watchlists.Where(list => list.Id != id).ToArray()
        }, token), null, "Watchlist removed.");
    }

    private Task AddEntryAsync()
    {
        var id = SelectedList?.Id;
        var symbol = Symbol.Trim().ToUpperInvariant();
        var exchange = Exchange.Trim().ToUpperInvariant();
        if (id is null || symbol.Length is 0 or > 30 || exchange.Length > 30)
            return Invalid("Select a list and enter a symbol; exchange is optional. Each is limited to 30 characters.");
        if (SelectedList!.Entries.Any(entry => string.Equals(entry.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Exchange ?? "", exchange, StringComparison.OrdinalIgnoreCase)))
            return Invalid("That symbol and exchange are already in the selected list.");
        var item = new WatchlistEntry(symbol, exchange.Length == 0 ? null : exchange);
        return UpdateListAsync(id.Value, list =>
        {
            if (list.Entries.Any(entry => string.Equals(entry.Symbol, item.Symbol, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.Exchange ?? "", item.Exchange ?? "", StringComparison.OrdinalIgnoreCase)))
                throw new LocalWorkspaceConflictException("That listing is already in the list. Reload local lists.");
            return list with { Entries = [.. list.Entries, item] };
        }, "Listing added locally.");
    }

    private Task DeleteEntryAsync()
    {
        if (SelectedList is null || SelectedEntry is null) return Invalid("Select a listing to remove.");
        var item = SelectedEntry;
        return UpdateListAsync(SelectedList.Id, list => list with
        {
            Entries = list.Entries.Where(entry => entry != item).ToArray()
        }, "Listing removed.");
    }

    private Task MoveEntryAsync(int direction)
    {
        if (SelectedList is null || SelectedEntry is null) return Invalid("Select a listing to move.");
        var item = SelectedEntry;
        return UpdateListAsync(SelectedList.Id, list =>
        {
            var entries = list.Entries.ToList();
            var index = entries.IndexOf(item);
            var target = index + direction;
            if (index >= 0 && target >= 0 && target < entries.Count)
                (entries[index], entries[target]) = (entries[target], entries[index]);
            return list with { Entries = entries };
        }, "Watchlist order saved.");
    }

    private Task UpdateListAsync(Guid id, Func<Watchlist, Watchlist> update, string message) =>
        RunAsync(token => UpdateWorkAsync(state =>
        {
            if (!state.Watchlists.Any(list => list.Id == id))
                throw new LocalWorkspaceConflictException("The selected list no longer exists. Reload local lists.");
            return state with { Watchlists = state.Watchlists.Select(list => list.Id == id ? update(list) : list).ToArray() };
        }, token), id, message);

    private async Task RunAsync(Func<CancellationToken, Task<LocalWorkspace>> work, Guid? selectedId, string message)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await _taskRunner.ExecuteAsync(work, result => ApplyOnUi(result, selectedId, message));
        }
        catch (InvalidDataException)
        {
            Status = "Local watchlists could not be read because the workspace data is invalid.";
        }
        catch (IOException)
        {
            Status = "Local watchlists could not be accessed. Check the local storage location and try again.";
        }
        catch (UnauthorizedAccessException)
        {
            Status = "Local watchlists could not be accessed. Check the local storage location and try again.";
        }
        catch (LocalWorkspaceConflictException ex)
        {
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Task Invalid(string message)
    {
        Status = message;
        return Task.CompletedTask;
    }

    #endregion
}
