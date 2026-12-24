using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Dispatching;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Views;

namespace MarketDeskAI.Tests;

public sealed class Phase3WpfSmokeTests
{
    [Fact]
    public void IsolatedOfflinePagesCreateCompareExportAndEvaluate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var host = new Window { Width = 1100, Height = 900, Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                var store = new LocalWorkspaceStore(directory);
                var sample = new SampleMarketDataClient();
                var market = new MarketDataService(sample, sample, Path.Combine(directory, "cache"));
                var alerts = new AlertEvaluator(store);
                var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
                var runner = new TaskRunner(new UIDispatcher(dispatcher));

                var watchlists = new WatchlistsPageViewModel(store, runner);
                host.Content = new WatchlistsPageView { DataContext = watchlists };
                host.Show();
                PumpUntil(() => watchlists.Status == "Local watchlists loaded.", dispatcher);
                watchlists.ListName = "Smoke list";
                Click(host, "Create", watchlists.CreateCommand, dispatcher);
                watchlists.Symbol = "DEMO";
                watchlists.Exchange = "SAMPLE";
                Click(host, "Add listing", watchlists.AddEntryCommand, dispatcher);
                Assert.Single(watchlists.Entries);
                watchlists.ListName = "Renamed";
                Click(host, "Rename", watchlists.RenameCommand, dispatcher);
                Assert.Equal("Renamed", watchlists.SelectedList?.Name);
                watchlists.SelectedEntry = watchlists.Entries[0];
                Click(host, "Remove listing", watchlists.DeleteEntryCommand, dispatcher);
                Assert.Empty(watchlists.Entries);
                Click(host, "Add listing", watchlists.AddEntryCommand, dispatcher);

                var portfolio = new PortfolioPageViewModel(store, market, settings, runner, alerts);
                host.Content = new PortfolioPageView { DataContext = portfolio };
                PumpUntil(() => portfolio.Status == "Local holdings loaded.", dispatcher);
                portfolio.Symbol = "DEMO";
                portfolio.Exchange = "SAMPLE";
                portfolio.Quantity = "2";
                portfolio.CostPerUnit = "20";
                portfolio.Currency = "USD";
                Click(host, "Save holding", portfolio.SaveCommand, dispatcher);
                portfolio.CostPerUnit = "25";
                Click(host, "Save holding", portfolio.SaveCommand, dispatcher);
                Assert.Equal(25m, Assert.Single(portfolio.Rows).Holding.CostPerUnit);
                Click(host, "Load selected close", portfolio.LoadPriceCommand, dispatcher);
                Assert.NotNull(Assert.Single(portfolio.Rows).MarketValue);

                var alertPage = new AlertsPageViewModel(store, settings, runner);
                host.Content = new AlertsPageView { DataContext = alertPage };
                PumpUntil(() => alertPage.Status.StartsWith("Local alerts loaded."), dispatcher);
                alertPage.Symbol = "DEMO";
                alertPage.Exchange = "SAMPLE";
                alertPage.Threshold = "1";
                alertPage.Currency = "USD";
                Click(host, "Save alert", alertPage.SaveCommand, dispatcher);

                var csvPath = Path.Combine(directory, "comparison.csv");
                var compare = new ComparePageViewModel(market, settings, runner, new Picker(csvPath), alerts);
                host.Content = new ComparePageView { DataContext = compare };
                Click(host, "Compare", compare.CompareCommand, dispatcher);
                Assert.Equal(2, compare.Results.Count);
                Click(host, "Export CSV", compare.ExportCommand, dispatcher);
                Assert.Equal(ComparisonData.ToCsv(compare.ChartSeries), File.ReadAllText(csvPath));

                host.Content = new AlertsPageView { DataContext = alertPage };
                PumpUntil(() => alertPage.Alerts.Any(item => item.Triggered == true), dispatcher);
                var today = DateOnly.FromDateTime(DateTime.UtcNow);
                var latest = Enumerable.Range(0, 10).Select(offset => today.AddDays(-offset))
                    .First(date => date.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday);
                Assert.Equal(latest, DateOnly.FromDateTime(alertPage.Alerts[0].EvaluatedAt!.Value.Date));
                alertPage.SelectedAlert = alertPage.Alerts[0];
                alertPage.Threshold = "2";
                Click(host, "Save alert", alertPage.SaveCommand, dispatcher);
                Click(host, "Delete alert", alertPage.DeleteCommand, dispatcher);
                Assert.Empty(alertPage.Alerts);

                host.Content = new PortfolioPageView { DataContext = portfolio };
                portfolio.SelectedRow = portfolio.Rows[0];
                Click(host, "Remove holding", portfolio.RemoveCommand, dispatcher);
                Assert.Empty(portfolio.Rows);

                host.Content = new WatchlistsPageView { DataContext = watchlists };
                Click(host, "Delete list", watchlists.DeleteListCommand, dispatcher);
                Assert.Empty(watchlists.Lists);

                var reference = new ReferencePageViewModel(market, settings, runner);
                host.Content = new ReferencePageView { DataContext = reference };
                PumpUntil(() => reference.Status.Contains("cached", StringComparison.OrdinalIgnoreCase), dispatcher);
                reference.Category = "Currencies";
                Assert.NotEmpty(reference.Results);

                var pagedCompare = new ComparePageViewModel(new PagedHistoryFixture(), settings, runner, new Picker(csvPath), alerts);
                host.Content = new ComparePageView { DataContext = pagedCompare };
                Click(host, "Compare", pagedCompare.CompareCommand, dispatcher);
                Assert.Empty(pagedCompare.Results);
                Assert.Equal(2, pagedCompare.MorePages.Count);
                Click(host, "Load next page", pagedCompare.LoadNextPageCommand, dispatcher);
                Click(host, "Load next page", pagedCompare.LoadNextPageCommand, dispatcher);
                Assert.Equal(2, pagedCompare.Results.Count);
                Assert.Contains("currency consistency cannot be verified", pagedCompare.CurrencyStatus);
                Assert.Equal("Unknown", pagedCompare.Results[0].CurrencyDisplay);

                var conflictFixture = new ConflictingCurrencyFixture();
                var conflicting = new ComparePageViewModel(conflictFixture, settings, runner, new Picker(csvPath), alerts);
                host.Content = new ComparePageView { DataContext = conflicting };
                Click(host, "Compare", conflicting.CompareCommand, dispatcher);
                Assert.True(conflicting.HasSuggestedStart);
                var suggest = Descendants(host).OfType<Button>().Single(item => Equals(item.Content, "Use suggested start date"));
                Assert.True(suggest.IsEnabled);
                ((IInvokeProvider)new ButtonAutomationPeer(suggest)).Invoke();
                PumpUntil(() => !conflicting.HasSuggestedStart, dispatcher);
                Assert.Equal(DateTime.UtcNow.Date.AddDays(-3), conflicting.From);
                Assert.Equal(2, conflictFixture.Calls);
                Click(host, "Compare", conflicting.CompareCommand, dispatcher);
                Assert.Equal(2, conflicting.Results.Count);

                var liveSettings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
                var referenceFixture = new ReferenceFixture();
                var providerReference = new ReferencePageViewModel(market, liveSettings, runner, referenceFixture);
                host.Content = new ReferencePageView { DataContext = providerReference };
                PumpUntil(() => providerReference.Status.Contains("cached", StringComparison.OrdinalIgnoreCase), dispatcher);
                Assert.Equal(0, referenceFixture.Requests);
                Click(host, "Show cached provider page", providerReference.CachedProviderCommand, dispatcher);
                Assert.Equal(0, referenceFixture.Requests);
                Click(host, "Load provider page", providerReference.LoadProviderCommand, dispatcher);
                Assert.Equal("TEST", Assert.Single(providerReference.Results).Code);
                Assert.Equal(1, referenceFixture.Requests);

                host.Content = new ComparePageView { DataContext = pagedCompare };
                host.UpdateLayout();
                var preview = Environment.GetEnvironmentVariable("MARKETDESK_PHASE3_PREVIEW");
                if (!string.IsNullOrWhiteSpace(preview))
                {
                    var image = new RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    image.Render(host);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using var output = File.Create(preview);
                    encoder.Save(output);
                }
            }
            catch (Exception ex) { failure = ex; }
            finally { host.Close(); dispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        try { if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw(); }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    private static void Click(DependencyObject root, string caption, AsyncRelayCommand command, Dispatcher dispatcher)
    {
        var button = Descendants(root).OfType<Button>().Single(item => Equals(item.Content, caption));
        var started = false;
        void OnCanExecuteChanged(object? sender, EventArgs args) => started |= command.IsExecuting;
        command.CanExecuteChanged += OnCanExecuteChanged;
        try
        {
            PumpUntil(() => button.IsEnabled && command.CanExecute(null), dispatcher);
            ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
            PumpUntil(() => started && !command.IsExecuting, dispatcher);
        }
        finally { command.CanExecuteChanged -= OnCanExecuteChanged; }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in Descendants(child)) yield return descendant;
    }

    private static void PumpUntil(Func<bool> condition, Dispatcher dispatcher)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for isolated WPF smoke interaction.");
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) =>
            {
                frame.Continue = false;
            }, dispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    private sealed class Picker(string path) : MarketDeskAI.Core.Abstractions.ISaveCsvPicker
    {
        public string? PickPath() => path;
    }

    private sealed class PagedHistoryFixture : IMarketDataService
    {
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            var day = offset == 1 ? 2 : symbol == "DEMO" ? 3 : 1;
            var bar = new EodBar(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-day), TimeSpan.Zero), null, null, null, 100, 10, symbol, symbol == "DEMO" ? null : "USD", exchange);
            return Task.FromResult(new MarketSnapshot<MarketPage<EodBar>>(new([bar], offset, 1, 2), "Synthetic fixture", DateTimeOffset.UtcNow, false));
        }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
    }

    private sealed class ReferenceFixture : IReferenceDataService
    {
        public int Requests { get; private set; }
        public Task<MarketSnapshot<MarketPage<MarketReference>>?> GetCachedReferenceAsync(ReferenceCategory category, int offset, CancellationToken token) =>
            Task.FromResult<MarketSnapshot<MarketPage<MarketReference>>?>(null);
        public Task<MarketSnapshot<MarketPage<MarketReference>>> GetReferenceAsync(ReferenceCategory category, int offset, bool refresh, CancellationToken token)
        {
            Requests++;
            return Task.FromResult(new MarketSnapshot<MarketPage<MarketReference>>(
                new([new MarketReference("TEST", "Synthetic exchange", "Fixture")], 0, 1, 1), "Synthetic fixture", DateTimeOffset.UtcNow, false));
        }
    }

    private sealed class ConflictingCurrencyFixture : IMarketDataService
    {
        public int Calls { get; private set; }
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            Calls++;
            var bars = Enumerable.Range(2, 3).Select(daysAgo =>
            {
                var date = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-daysAgo), TimeSpan.Zero);
                return new EodBar(date, null, null, null, 100, 10, symbol,
                    symbol == "DEMO" && daysAgo == 4 ? "EUR" : "USD", exchange);
            }).Where(bar => DateOnly.FromDateTime(bar.Date.Date) >= from && DateOnly.FromDateTime(bar.Date.Date) <= to).ToArray();
            return Task.FromResult(new MarketSnapshot<MarketPage<EodBar>>(new(bars, 0, bars.Length, bars.Length), "Synthetic fixture", DateTimeOffset.UtcNow, false));
        }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
    }
}
