using System.Collections.ObjectModel;
using System.Globalization;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Services.Navigation;

namespace MarketDeskAI.Core.ViewModels;

public sealed class AlertsPageViewModel : PageViewModel
{
    private readonly ILocalWorkspaceStore _store;
    private readonly SettingsPageViewModel _settings;
    private readonly TaskRunner _runner;
    private PriceAlert? _selected;
    private string _symbol = "", _exchange = "", _threshold = "", _currency = "";
    private string _status = "Alerts evaluate only when EOD history is explicitly loaded.";
    private AlertCondition _condition;
    private bool _enabled = true, _busy;

    public AlertsPageViewModel(ILocalWorkspaceStore store, SettingsPageViewModel settings, TaskRunner runner)
        : base(PageCatalog.All.Single(page => page.Id == "alerts"))
    {
        _store = store;
        _settings = settings;
        _runner = runner;
        ReloadCommand = new AsyncRelayCommand(RefreshAsync);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        DeleteCommand = new AsyncRelayCommand(DeleteAsync);
        NewCommand = new RelayCommand(_ => ClearForm());
    }

    public ObservableCollection<PriceAlert> Alerts { get; } = [];
    public Array Conditions { get; } = Enum.GetValues<AlertCondition>();
    public PriceAlert? SelectedAlert
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value) || value is null) return;
            Symbol = value.Symbol;
            Exchange = value.Exchange ?? "";
            Threshold = value.Threshold.ToString(CultureInfo.CurrentCulture);
            Currency = value.ExpectedCurrency ?? "";
            Condition = value.Condition;
            Enabled = value.Enabled;
        }
    }
    public string Symbol { get => _symbol; set => SetProperty(ref _symbol, value); }
    public string Exchange { get => _exchange; set => SetProperty(ref _exchange, value); }
    public string Threshold { get => _threshold; set => SetProperty(ref _threshold, value); }
    public string Currency { get => _currency; set => SetProperty(ref _currency, value); }
    public AlertCondition Condition
    {
        get => _condition;
        set
        {
            if (!SetProperty(ref _condition, value)) return;
            if (!IsClosePrice) Currency = "";
            OnPropertyChanged(nameof(IsClosePrice));
        }
    }
    public bool IsClosePrice => Condition is AlertCondition.CloseAbove or AlertCondition.CloseBelow;
    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string ModeStatus => _settings.UseSampleData ? "New alerts use synthetic sample data." : "New alerts use Marketstack data.";
    public bool IsBusy { get => _busy; private set { if (SetProperty(ref _busy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public bool IsNotBusy => !IsBusy;
    public AsyncRelayCommand ReloadCommand { get; }
    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public RelayCommand NewCommand { get; }

    #region TaskRunner work and UI continuations
    private Task<LocalWorkspace> ReadWorkAsync(CancellationToken token) => _store.ReadAsync(token);
    private Task<LocalWorkspace> UpdateWorkAsync(Func<LocalWorkspace, LocalWorkspace> update, CancellationToken token) =>
        _store.UpdateAsync(update, token);
    private void ApplyOnUi(LocalWorkspace workspace, Guid? id, string message)
    {
        Alerts.Clear();
        foreach (var alert in workspace.Alerts) Alerts.Add(alert);
        SelectedAlert = Alerts.FirstOrDefault(alert => alert.Id == id);
        OnPropertyChanged(nameof(ModeStatus));
        Status = message;
    }
    #endregion

    #region TaskRunner calls
    public Task RefreshAsync() => RunAsync(ReadWorkAsync, SelectedAlert?.Id, "Local alerts loaded. No market data requested.");

    private Task SaveAsync()
    {
        var symbol = Symbol.Trim().ToUpperInvariant();
        var exchange = Exchange.Trim().ToUpperInvariant();
        var currency = Currency.Trim().ToUpperInvariant();
        var isClosePrice = IsClosePrice;
        if (symbol.Length is 0 or > 30 || exchange.Length is 0 or > 30 ||
            !decimal.TryParse(Threshold, NumberStyles.Number, CultureInfo.CurrentCulture, out var threshold) ||
            (isClosePrice && threshold < 0))
            return Invalid("Enter a symbol, exchange and valid threshold. Close-price thresholds cannot be negative.");
        if (((isClosePrice && Enabled) || currency.Length > 0) &&
            (currency.Length != 3 || currency.Any(character => character is < 'A' or > 'Z')))
            return Invalid("Enter the three-letter currency of a close-price threshold, such as USD.");
        var old = SelectedAlert;
        var sample = old?.UseSampleData ?? _settings.UseSampleData;
        var alert = new PriceAlert(old?.Id ?? Guid.NewGuid(), symbol, exchange,
            Condition, threshold, Enabled, sample, ExpectedCurrency: currency.Length == 0 ? null : currency);
        return RunAsync(token => UpdateWorkAsync(state =>
        {
            var current = state.Alerts.FirstOrDefault(item => item.Id == alert.Id);
            if (old is not null && current is null)
                throw new LocalWorkspaceConflictException("The selected alert no longer exists. Reload local alerts.");
            var updated = alert;
            if (current is not null && current.Symbol == alert.Symbol && current.Exchange == alert.Exchange &&
                current.Condition == alert.Condition && current.Threshold == alert.Threshold &&
                current.ExpectedCurrency == alert.ExpectedCurrency)
                updated = alert with { EvaluatedAt = current.EvaluatedAt, LastClose = current.LastClose, Triggered = current.Triggered,
                    Source = current.Source, RetrievedAt = current.RetrievedAt, IsStale = current.IsStale,
                    LastCurrency = current.LastCurrency, CurrencyVerified = current.CurrencyVerified };
            return state with { Alerts = [.. state.Alerts.Where(item => item.Id != alert.Id), updated] };
        }, token), alert.Id, "Alert saved locally.");
    }
    private Task DeleteAsync()
    {
        var alert = SelectedAlert;
        if (alert is null) return Invalid("Select an alert to remove.");
        return RunAsync(token => UpdateWorkAsync(state => state with
        {
            Alerts = state.Alerts.Where(item => item.Id != alert.Id).ToArray()
        }, token), null, "Alert removed.");
    }
    private async Task RunAsync(Func<CancellationToken, Task<LocalWorkspace>> work, Guid? id, string message)
    {
        if (IsBusy) return;
        IsBusy = true;
        try { await _runner.ExecuteAsync(work, result => ApplyOnUi(result, id, message)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Status = "Local alerts could not be accessed or are invalid.";
        }
        catch (LocalWorkspaceConflictException ex) { Status = ex.Message; }
        finally { IsBusy = false; }
    }
    private void ClearForm()
    {
        SelectedAlert = null;
        Symbol = Exchange = Threshold = Currency = "";
        Enabled = true;
        Condition = AlertCondition.CloseAbove;
        OnPropertyChanged(nameof(ModeStatus));
    }
    private Task Invalid(string message) { Status = message; return Task.CompletedTask; }
    #endregion
}
