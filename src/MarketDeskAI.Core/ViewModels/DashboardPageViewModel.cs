using System.Collections.ObjectModel;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class DashboardPageViewModel : PageViewModel
{
    private readonly ILocalWorkspaceStore _store;
    private readonly TaskRunner _runner;
    private int _watchlists, _holdings, _alerts;
    private bool _busy;
    private string _status = "Local overview has not been loaded.";

    public DashboardPageViewModel(ILocalWorkspaceStore store, TaskRunner runner)
        : base(PageCatalog.All.Single(page => page.Id == "dashboard"))
    {
        _store = store;
        _runner = runner;
        ReloadCommand = new AsyncRelayCommand(RefreshAsync);
    }

    public int WatchlistCount { get => _watchlists; private set => SetProperty(ref _watchlists, value); }
    public int HoldingCount { get => _holdings; private set => SetProperty(ref _holdings, value); }
    public int AlertCount { get => _alerts; private set => SetProperty(ref _alerts, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public ObservableCollection<PortfolioCurrencySummary> Costs { get; } = [];
    public AsyncRelayCommand ReloadCommand { get; }

    #region TaskRunner work and UI continuations
    private Task<LocalWorkspace> ReadWorkAsync(CancellationToken token) => _store.ReadAsync(token);
    private void ApplyOnUi(LocalWorkspace workspace)
    {
        WatchlistCount = workspace.Watchlists.Count;
        HoldingCount = workspace.Holdings.Count;
        AlertCount = workspace.Alerts.Count;
        Costs.Clear();
        foreach (var cost in PortfolioValuation.Summarize(workspace.Holdings.Select(holding => PortfolioValuation.Row(holding, null))))
            Costs.Add(cost);
        Status = "Local overview loaded. Market values require an explicit close on the Portfolio page.";
    }
    #endregion

    #region TaskRunner calls
    public async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await _runner.ExecuteAsync(ReadWorkAsync, ApplyOnUi); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { Status = "The local overview could not be loaded."; }
        finally { IsBusy = false; }
    }
    #endregion
}
