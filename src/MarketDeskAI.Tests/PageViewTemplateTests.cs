using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MarketDeskAI;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Dispatching;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using MarketDeskAI.Views;

namespace MarketDeskAI.Tests;

public sealed class PageViewTemplateTests
{
    [Fact]
    public void MainWindowTemplates_MapEveryPageViewModelToItsDedicatedView()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                var templates = window.Resources.Values
                    .OfType<DataTemplate>()
                    .Where(template => template.DataType is Type)
                    .ToDictionary(template => (Type)template.DataType);
                var expectedViews = new Dictionary<Type, Type>
                {
                    [typeof(DashboardPageViewModel)] = typeof(DashboardPageView),
                    [typeof(MarketOverviewPageViewModel)] = typeof(MarketOverviewPageView),
                    [typeof(TickerSearchPageViewModel)] = typeof(TickerSearchPageView),
                    [typeof(WatchlistsPageViewModel)] = typeof(WatchlistsPageView),
                    [typeof(PortfolioPageViewModel)] = typeof(PortfolioPageView),
                    [typeof(ComparePageViewModel)] = typeof(ComparePageView),
                    [typeof(AlertsPageViewModel)] = typeof(AlertsPageView),
                    [typeof(ReferencePageViewModel)] = typeof(ReferencePageView),
                    [typeof(NewsEventsPageViewModel)] = typeof(NewsEventsPageView),
                    [typeof(AiAssistantPageViewModel)] = typeof(AiAssistantPageView),
                    [typeof(DataSourcesPageViewModel)] = typeof(DataSourcesPageView),
                    [typeof(SettingsPageViewModel)] = typeof(SettingsPageView)
                };

                Assert.Equal(expectedViews.Count, templates.Count);
                foreach (var (viewModelType, viewType) in expectedViews)
                {
                    Assert.True(
                        templates.TryGetValue(viewModelType, out var template),
                        $"No DataTemplate is registered for {viewModelType.Name}.");
                    Assert.IsType(viewType, template!.LoadContent());
                }

                var settingsView = new SettingsPageView();
                var keyStatus = Assert.IsType<TextBlock>(settingsView.FindName("KeyStatus"));
                Assert.Equal(nameof(SettingsPageViewModel.MarketstackKeyStatusText),
                    BindingOperations.GetBinding(keyStatus, TextBlock.TextProperty)?.Path.Path);
                var mask = Assert.IsType<TextBlock>(settingsView.FindName("SavedKeyMask"));
                Assert.Contains(mask.Style.Setters.OfType<Setter>(),
                    setter => setter.Property == UIElement.VisibilityProperty && Equals(setter.Value, Visibility.Collapsed));
                var savedTrigger = Assert.Single(mask.Style.Triggers.OfType<DataTrigger>());
                Assert.Equal(nameof(SettingsPageViewModel.MarketstackKeyStatus),
                    Assert.IsType<Binding>(savedTrigger.Binding).Path.Path);
                Assert.Equal(CredentialStatus.Saved, savedTrigger.Value);
                Assert.Contains(savedTrigger.Setters.OfType<Setter>(),
                    setter => setter.Property == UIElement.VisibilityProperty && Equals(setter.Value, Visibility.Visible));

                VerifyTickerProgressVisibility();
                VerifyTickerSymbolPicker();
                VerifyBrowseInteraction();
                VerifySymbolPopupPlacement();
                VerifyCachedCatalogOnPageLoadAndModeChange();
                VerifyChartWheelIsolation();
                VerifyHistoryCharts();
                VerifyControlTooltips(window);
                VerifyRemoveKeyCommand();
                window.Close();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var descendant in LogicalDescendants(child))
                yield return descendant;
    }

    private static void VerifyControlTooltips(MainWindow window)
    {
        foreach (var view in new UserControl[] { new SettingsPageView(), new TickerSearchPageView(), new DashboardPageView(),
                     new WatchlistsPageView(), new PortfolioPageView(), new ComparePageView(), new AlertsPageView(), new ReferencePageView() })
        {
            var controls = LogicalDescendants(view).OfType<Control>()
                .Where(control => control is Button or CheckBox or ComboBox or DatePicker or DataGrid or PasswordBox or TextBox or ScottPlot.WPF.WpfPlot)
                .ToArray();
            Assert.NotEmpty(controls);
            Assert.All(controls, control => Assert.False(string.IsNullOrWhiteSpace(control.ToolTip as string), $"{control.GetType().Name} has no tooltip."));
            foreach (var button in controls.OfType<Button>().Where(button =>
                BindingOperations.GetBinding(button, Button.CommandProperty) is not null))
                Assert.True(ToolTipService.GetShowOnDisabled(button));
        }

        var navigation = Assert.Single(LogicalDescendants(window).OfType<ItemsControl>(),
            control => control.ItemTemplate is not null);
        var navigationButton = Assert.IsType<Button>(navigation.ItemTemplate.LoadContent());
        Assert.NotNull(BindingOperations.GetBinding(navigationButton, FrameworkElement.ToolTipProperty));
    }

    private static void VerifyRemoveKeyCommand()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var oldContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var credentials = new PendingDeleteCredentials();
        var viewModel = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()), credentials);
        var view = new SettingsPageView { DataContext = viewModel };
        var host = new Window { Content = view, Width = 900, Height = 700, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            var input = Assert.IsType<PasswordBox>(view.FindName("MarketstackKey"));
            input.Password = "synthetic-entry";
            var remove = Assert.Single(LogicalDescendants(view).OfType<Button>(), button => Equals(button.Content, "Remove saved key"));
            Assert.Same(viewModel.DeleteKeyCommand, remove.Command);
            var finished = WhenCommandFinished(viewModel.DeleteKeyCommand);
            ((IInvokeProvider)new ButtonAutomationPeer(remove)).Invoke();
            PumpUntil(credentials.Started.Task, dispatcher);
            Assert.Equal(string.Empty, input.Password);
            credentials.Complete.SetResult();
            PumpUntil(finished, dispatcher);
            Assert.Equal(CredentialStatus.NotSaved, viewModel.MarketstackKeyStatus);
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private sealed class PendingDeleteCredentials : ICredentialStore
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task SaveAsync(string name, string secret, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task DeleteAsync(string name, CancellationToken cancellationToken = default)
        {
            Started.SetResult();
            await Complete.Task.WaitAsync(cancellationToken);
        }
    }

    private static void VerifyChartWheelIsolation()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var view = new TickerSearchPageView();
        var host = new Window { Content = view, Width = 900, Height = 500, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            foreach (var name in new[] { "PricePlot", "VolumePlot" })
                Assert.IsType<ScottPlot.WPF.WpfPlot>(view.FindName(name)).Visibility = Visibility.Visible;
            host.UpdateLayout();
            var scroll = Assert.Single(Assert.IsType<Grid>(view.Content).Children.OfType<ScrollViewer>());
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
            host.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
            var initialOffset = scroll.VerticalOffset;
            foreach (var name in new[] { "PricePlot", "VolumePlot" })
            {
                var plot = Assert.IsType<ScottPlot.WPF.WpfPlot>(view.FindName(name));
                plot.ApplyTemplate();
                var surface = Assert.IsAssignableFrom<UIElement>(plot.Template.FindName("PART_SKElement", plot));
                var surfaceReceivedWheel = false;
                surface.MouseWheel += (_, e) => surfaceReceivedWheel = !e.Handled;
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.MouseWheelEvent };
                surface.RaiseEvent(wheel);
                PumpUntil(dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, dispatcher);
                Assert.True(surfaceReceivedWheel);
                Assert.True(wheel.Handled);
                Assert.Equal(initialOffset, scroll.VerticalOffset);
            }

            var pageWheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.MouseWheelEvent };
            scroll.RaiseEvent(pageWheel);
            PumpUntil(dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, dispatcher);
            Assert.True(scroll.VerticalOffset > initialOffset);
        }
        finally
        {
            host.Close();
        }
    }

    private static void VerifyHistoryCharts()
    {
        var oldContext = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var service = new ChartHistoryData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, new TestBudget(), new TaskRunner(new UIDispatcher(dispatcher)))
        {
            SelectedTicker = new Ticker("DEMO", "Synthetic", "SAMPLE"),
            From = new DateTime(2025, 1, 1),
            To = new DateTime(2025, 1, 31)
        };
        var view = new TickerSearchPageView { DataContext = viewModel, Background = Brushes.White };
        var host = new Window { Content = view, Width = 1100, Height = 900, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            var cacheFinished = WhenBusyFinishes(viewModel);
            host.Show();
            PumpUntil(cacheFinished, dispatcher);
            PumpUntil(viewModel.HistoryCommand.ExecuteAsync(), dispatcher);
            host.UpdateLayout();

            var price = Assert.IsType<ScottPlot.WPF.WpfPlot>(view.FindName("PricePlot"));
            var volume = Assert.IsType<ScottPlot.WPF.WpfPlot>(view.FindName("VolumePlot"));
            var candles = Assert.Single(price.Plot.PlottableList.OfType<ScottPlot.Plottables.CandlestickPlot>());
            var bars = Assert.Single(volume.Plot.PlottableList.OfType<ScottPlot.Plottables.BarPlot>());
            Assert.Equal(30, candles.Data.GetOHLCs().Count);
            Assert.Equal(30, bars.Bars.Count);
            Assert.Equal(Visibility.Visible, price.Visibility);
            Assert.Equal(Visibility.Visible, volume.Visibility);
            Assert.Contains("Synthetic history", viewModel.HistoryStatus);
            Assert.Contains("stale", viewModel.HistoryStatus, StringComparison.OrdinalIgnoreCase);
            Assert.True(viewModel.HistoryHasNext);
            var priceLimits = price.Plot.Axes.GetLimits();
            var volumeLimits = volume.Plot.Axes.GetLimits();
            Assert.Equal(priceLimits.Left, volumeLimits.Left);
            Assert.Equal(priceLimits.Right, volumeLimits.Right);

            var previewPath = Environment.GetEnvironmentVariable("MARKETDESK_CHART_PREVIEW");
            if (!string.IsNullOrEmpty(previewPath))
            {
                var scroll = Assert.Single(Assert.IsType<Grid>(view.Content).Children.OfType<ScrollViewer>());
                var historyStatus = Assert.IsType<TextBlock>(view.FindName("HistorySourceStatus"));
                var offset = historyStatus.TranslatePoint(new Point(), scroll).Y + scroll.VerticalOffset;
                scroll.ScrollToVerticalOffset(Math.Max(0, offset - 20));
                PumpUntil(dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, dispatcher);
                host.UpdateLayout();
                var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(previewPath);
                encoder.Save(output);
            }

            PumpUntil(viewModel.NextHistoryCommand.ExecuteAsync(), dispatcher);
            Assert.Empty(price.Plot.PlottableList.OfType<ScottPlot.Plottables.CandlestickPlot>());
            Assert.Single(volume.Plot.PlottableList.OfType<ScottPlot.Plottables.BarPlot>());
            Assert.Equal(Visibility.Collapsed, price.Visibility);
            Assert.Contains("No valid OHLC", Assert.IsType<TextBlock>(view.FindName("PriceChartMessage")).Text);
            Assert.Equal(2, service.Offsets.Count);
            Assert.Equal(30, service.Offsets[1]);
            Assert.False(viewModel.HistoryHasNext);

            service.Empty = true;
            PumpUntil(viewModel.RefreshHistoryCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(Visibility.Collapsed, price.Visibility);
            Assert.Equal(Visibility.Collapsed, volume.Visibility);
            Assert.Contains("No history", Assert.IsType<TextBlock>(view.FindName("VolumeChartMessage")).Text);

            service.Empty = false;
            service.Flat = true;
            PumpUntil(viewModel.RefreshHistoryCommand.ExecuteAsync(), dispatcher);
            Assert.Single(price.Plot.PlottableList.OfType<ScottPlot.Plottables.CandlestickPlot>());
            Assert.Single(volume.Plot.PlottableList.OfType<ScottPlot.Plottables.BarPlot>());
            var flatPriceLimits = price.Plot.Axes.GetLimits();
            var zeroVolumeLimits = volume.Plot.Axes.GetLimits();
            Assert.True(flatPriceLimits.Top > flatPriceLimits.Bottom);
            Assert.True(zeroVolumeLimits.Top > zeroVolumeLimits.Bottom);
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private sealed class ChartHistoryData : IMarketDataService
    {
        public List<int> Offsets { get; } = [];
        public bool Empty { get; set; }
        public bool Flat { get; set; }
        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) =>
            Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(null);
        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) => throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            Offsets.Add(offset);
            var date = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
            EodBar[] rows = Empty ? [] : Flat
                ? [new EodBar(date, 10, 10, 10, 10, 0, "DEMO", "USD", "SAMPLE")]
                : offset == 0
                ? Enumerable.Range(0, 30).Select(i =>
                {
                    decimal open = 100 + i + i % 4;
                    decimal close = open + (i % 3 == 0 ? -3 : 2);
                    return new EodBar(date.AddDays(i), open, Math.Max(open, close) + 2, Math.Min(open, close) - 2,
                        close, 800000 + i * 12000, "DEMO", "USD", "SAMPLE");
                }).ToArray()
                : [new EodBar(date.AddDays(30), 100, null, 98, 101, 1000000, "DEMO", "USD", "SAMPLE")];
            var total = Empty ? 0 : Flat ? 1 : 31;
            return Task.FromResult(new MarketSnapshot<MarketPage<EodBar>>(
                new MarketPage<EodBar>(rows, offset, rows.Length, total), "Synthetic history", date, true));
        }
    }

    private static void VerifyCachedCatalogOnPageLoadAndModeChange()
    {
        var oldContext = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var service = new CachedUiMarketData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, new TestBudget(), new TaskRunner(new UIDispatcher(dispatcher))) { Query = "typed" };
        var view = new TickerSearchPageView { DataContext = viewModel };
        var host = new Window { Content = view, Width = 900, Height = 700, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            var sampleLoaded = WhenSearchStatusContains(viewModel, "Synthetic sample");
            host.Show();
            host.UpdateLayout();
            PumpUntil(sampleLoaded, dispatcher);
            var picker = Assert.IsType<ComboBox>(view.FindName("SymbolPicker"));
            Assert.Equal("typed", viewModel.Query);
            Assert.Equal("DEMO", Assert.IsType<Ticker>(Assert.Single(picker.Items)).Symbol);
            Assert.Contains("Synthetic sample", viewModel.SearchStatus);
            Assert.Equal(0, service.SearchCalls);

            var marketstackLoaded = WhenSearchStatusContains(viewModel, "Marketstack v2");
            settings.UseSampleData = false;
            PumpUntil(marketstackLoaded, dispatcher);
            Assert.Equal("typed", viewModel.Query);
            Assert.Equal("MSFT", Assert.IsType<Ticker>(Assert.Single(picker.Items)).Symbol);
            Assert.Contains("Marketstack v2", viewModel.SearchStatus);
            Assert.Contains("stale; refresh manually", viewModel.SearchStatus);
            picker.SelectedItem = picker.Items[0];
            Assert.Equal("XNAS", viewModel.SelectedTicker?.Exchange);
            Assert.Equal("MSFT", viewModel.Query);

            sampleLoaded = WhenSearchStatusContains(viewModel, "Synthetic sample");
            settings.UseSampleData = true;
            PumpUntil(sampleLoaded, dispatcher);
            Assert.Equal("MSFT", viewModel.Query);
            Assert.Null(viewModel.SelectedTicker);
            Assert.Equal("DEMO", Assert.IsType<Ticker>(Assert.Single(picker.Items)).Symbol);
            Assert.Equal(3, service.CacheReads);
            Assert.Equal(0, service.SearchCalls);
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private static void VerifySymbolPopupPlacement()
    {
        var oldContext = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var viewModel = new TickerSearchPageViewModel(new SelectorMarketData(),
            new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), new TestBudget(), new TaskRunner(new UIDispatcher(dispatcher)));
        viewModel.Results.Add(new Ticker("LONGSYMBOL", "A long company name used to exercise the positioning of the expanded ticker dropdown", "XNAS"));
        var view = new TickerSearchPageView { DataContext = viewModel };
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var navigation = new Border();
        layout.Children.Add(navigation);
        Grid.SetColumn(view, 1);
        layout.Children.Add(view);
        var host = new Window { Content = layout, Width = 1100, Height = 500, Left = 100, Top = 100, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            var picker = Assert.IsType<ComboBox>(view.FindName("SymbolPicker"));
            foreach (var width in new[] { 1100d, 600d })
            {
                host.Width = width;
                host.Left = SystemParameters.WorkArea.Right - width - 10;
                host.UpdateLayout();
                picker.IsDropDownOpen = true;
                PumpUntil(dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, dispatcher);
                var popup = Assert.IsType<Popup>(picker.Template.FindName("PART_Popup", picker));
                var content = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
                var pickerLeft = picker.PointToScreen(new Point()).X;
                var popupLeft = content.PointToScreen(new Point()).X;
                Assert.True(Math.Abs(pickerLeft - popupLeft) < 2,
                    $"Popup should start at the symbol field for window width {width}: field={pickerLeft}, popup={popupLeft}.");
                Assert.True(popupLeft >= navigation.PointToScreen(new Point(navigation.ActualWidth, 0)).X);
                Assert.True(content.ActualWidth >= picker.ActualWidth);
                var availableWidth = view.ActualWidth - picker.TranslatePoint(new Point(), view).X;
                Assert.True(content.ActualWidth <= availableWidth,
                    $"Popup should fit in the content area: popup={content.ActualWidth}, available={availableWidth}.");
                if (width == 600)
                {
                    var item = Assert.IsType<ComboBoxItem>(picker.ItemContainerGenerator.ContainerFromIndex(0));
                    var symbol = Assert.Single(Descendants<TextBlock>(item), text => text.Text == "LONGSYMBOL");
                    Assert.True(symbol.ActualWidth >= symbol.DesiredSize.Width);
                    var viewer = Assert.Single(Descendants<ScrollViewer>(content));
                    Assert.Equal(ScrollBarVisibility.Auto, viewer.HorizontalScrollBarVisibility);
                    Assert.True(viewer.ScrollableWidth > 0, "Long names must remain accessible with horizontal scrolling.");
                    Assert.True(symbol.PointToScreen(new Point(symbol.ActualWidth, 0)).X <=
                        viewer.PointToScreen(new Point(viewer.ViewportWidth, 0)).X,
                        "The symbol should be fully visible without horizontal scrolling.");
                }
                else
                {
                    host.Width = 600;
                    host.Left = SystemParameters.WorkArea.Right - 610;
                    host.UpdateLayout();
                    PumpUntil(dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, dispatcher);
                    var resizedWidth = view.ActualWidth - picker.TranslatePoint(new Point(), view).X;
                    Assert.True(content.ActualWidth <= resizedWidth,
                        $"An open popup should fit after resizing: popup={content.ActualWidth}, available={resizedWidth}.");
                }
                picker.IsDropDownOpen = false;
                PumpUntil(dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, dispatcher);
            }
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private static void VerifyBrowseInteraction()
    {
        var oldContext = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var service = new BrowseUiMarketData();
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(service, settings, new TestBudget(), new TaskRunner(new UIDispatcher(dispatcher)));
        var view = new TickerSearchPageView { DataContext = viewModel };
        var host = new Window { Content = view, Width = 600, Height = 400, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            var picker = Assert.IsType<ComboBox>(view.FindName("SymbolPicker"));
            var browse = Assert.IsType<Button>(view.FindName("BrowseSymbols"));
            Assert.Empty(picker.Items);
            Assert.Equal(0, service.Calls);
            const string error = "Search failed: Marketstack returned an invalid response (ticker symbol). Previously displayed data may be stale.";
            var failure = WhenStatus(viewModel, error);
            var finished = WhenCommandFinished(viewModel.BrowseCommand);
            ((IInvokeProvider)new ButtonAutomationPeer(browse)).Invoke();
            PumpUntil(failure, dispatcher);
            PumpUntil(finished, dispatcher);
            host.UpdateLayout();
            Assert.Empty(picker.Items);
            var grid = Assert.IsType<Grid>(view.Content);
            var scroll = Assert.Single(grid.Children.OfType<ScrollViewer>());
            var stack = Assert.IsType<StackPanel>(scroll.Content);
            var status = Assert.IsType<TextBlock>(view.FindName("SearchOperationStatus"));
            Assert.Equal(error, status.Text);
            var statusTop = status.TranslatePoint(new Point(0, 0), scroll).Y;
            Assert.True(statusTop >= 0 && statusTop + status.ActualHeight <= scroll.ActualHeight,
                $"Browse error is outside the visible viewport: top={statusTop}, height={status.ActualHeight}, viewport={scroll.ActualHeight}.");

            var loaded = WhenStatus(viewModel, "Search complete.");
            finished = WhenCommandFinished(viewModel.BrowseCommand);
            ((IInvokeProvider)new ButtonAutomationPeer(browse)).Invoke();
            PumpUntil(loaded, dispatcher);
            PumpUntil(finished, dispatcher);
            Assert.Equal(2, service.Calls);
            Assert.Equal(2, picker.Items.Count);

            picker.IsDropDownOpen = true;
            PumpUntil(dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task, dispatcher);
            var first = Assert.IsType<ComboBoxItem>(picker.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.True(first.IsVisible);
            var text = Descendants<TextBlock>(first).Select(item => item.Text).ToArray();
            Assert.Contains("MSFT", text);
            Assert.Contains("XNAS", text);
            var second = Assert.IsType<ComboBoxItem>(picker.ItemContainerGenerator.ContainerFromIndex(1));
            second.IsSelected = true;
            Assert.Equal("XALT", viewModel.SelectedTicker?.Exchange);

            var next = Assert.Single(stack.Children.OfType<WrapPanel>()
                .SelectMany(panel => panel.Children.OfType<Button>()), button => Equals(button.Content, "Next results"));
            var failed = WhenStatus(viewModel, error);
            finished = WhenCommandFinished(viewModel.NextSearchCommand);
            ((IInvokeProvider)new ButtonAutomationPeer(next)).Invoke();
            PumpUntil(failed, dispatcher);
            PumpUntil(finished, dispatcher);
            host.UpdateLayout();
            Assert.Equal(3, service.Calls);
            Assert.Equal(2, picker.Items.Count);
            Assert.Equal(error, status.Text);
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private static Task WhenSearchStatusContains(TickerSearchPageViewModel viewModel, string expected)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        System.ComponentModel.PropertyChangedEventHandler? handler = null;
        handler = (_, e) =>
        {
            if (e.PropertyName != nameof(viewModel.SearchStatus) || !viewModel.SearchStatus.Contains(expected)) return;
            viewModel.PropertyChanged -= handler;
            completion.TrySetResult();
        };
        viewModel.PropertyChanged += handler;
        return completion.Task;
    }

    private static Task WhenCommandFinished(AsyncRelayCommand command)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = command.IsExecuting;
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            if (command.IsExecuting) started = true;
            else if (started)
            {
                command.CanExecuteChanged -= handler;
                completion.TrySetResult();
            }
        };
        command.CanExecuteChanged += handler;
        return completion.Task;
    }

    private static Task WhenBusyFinishes(TickerSearchPageViewModel viewModel)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = viewModel.IsBusy;
        System.ComponentModel.PropertyChangedEventHandler? handler = null;
        handler = (_, e) =>
        {
            if (e.PropertyName != nameof(viewModel.IsBusy)) return;
            if (viewModel.IsBusy) started = true;
            else if (started)
            {
                viewModel.PropertyChanged -= handler;
                completion.TrySetResult();
            }
        };
        viewModel.PropertyChanged += handler;
        return completion.Task;
    }

    private static Task WhenStatus(TickerSearchPageViewModel viewModel, string expected)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TickerSearchPageViewModel.Status) && viewModel.Status == expected)
                completion.TrySetResult();
        };
        return completion.Task;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void VerifyTickerSymbolPicker()
    {
        var oldContext = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var service = new SelectorMarketData();
        var viewModel = new TickerSearchPageViewModel(service,
            new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), new TestBudget(), new TaskRunner(new UIDispatcher(dispatcher)));
        var view = new TickerSearchPageView { DataContext = viewModel };
        var host = new Window { Content = view, Width = 900, Height = 700, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        try
        {
            host.Show();
            host.UpdateLayout();
            var picker = Assert.IsType<ComboBox>(view.FindName("SymbolPicker"));
            Assert.True(picker.IsEditable);
            var editor = Assert.IsType<TextBox>(picker.Template.FindName("PART_EditableTextBox", picker));
            editor.Text = "M";
            Assert.Equal("M", viewModel.Query);
            Assert.Empty(service.Searches);

            PumpUntil(viewModel.SearchCommand.ExecuteAsync(), dispatcher);
            Assert.Single(service.Searches);
            Assert.Equal(2, picker.Items.Count);
            var display = Assert.IsType<StackPanel>(picker.ItemTemplate.LoadContent());
            Assert.Contains(display.Children.OfType<TextBlock>(), text =>
                BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path.Path == nameof(Ticker.Exchange));
            picker.SelectedItem = viewModel.Results[1];
            Assert.Equal("XALT", viewModel.SelectedTicker?.Exchange);
            viewModel.Results.Add(new Ticker("META", "Meta", "XNAS"));
            picker.SelectedItem = viewModel.Results[2];
            Assert.Equal("META", viewModel.SelectedTicker?.Symbol);
            Assert.Equal("META", viewModel.Query);
            var resultGrid = Assert.IsType<DataGrid>(view.FindName("TickerResults"));
            resultGrid.SelectedItem = viewModel.Results[1];
            Assert.Equal("XALT", viewModel.SelectedTicker?.Exchange);
            Assert.Same(viewModel.Results[1], picker.SelectedItem);
            Assert.Equal("MSFT", viewModel.Query);
            Assert.Single(service.Searches);
            Assert.Empty(service.Histories);
            PumpUntil(viewModel.HistoryCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(("MSFT", "XALT"), Assert.Single(service.Histories));
            editor.Text = "OTHER";
            Assert.Equal("OTHER", viewModel.Query);
            Assert.Null(viewModel.SelectedTicker);
            PumpUntil(viewModel.NextSearchCommand.ExecuteAsync(), dispatcher);
            Assert.Single(service.Searches);
            Assert.Equal("Search terms or mode changed. Start a new search.", viewModel.Status);
            picker.SelectedItem = viewModel.Results[1];

            PumpUntil(viewModel.NextSearchCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(2, service.Searches.Count);
            Assert.Equal(("M", 2), service.Searches[1]);
            Assert.Single(viewModel.Results);
            Assert.Equal("MSFT", viewModel.Query);
            PumpUntil(viewModel.NextSearchCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(("M", 3), service.Searches[2]);

            editor.Text = "OTHER";
            Assert.Equal("OTHER", viewModel.Query);
            Assert.Null(viewModel.SelectedTicker);
            Assert.Equal(3, service.Searches.Count);
            PumpUntil(viewModel.SearchCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(("OTHER", 0), service.Searches[3]);
            editor.Text = "CHANGED";
            PumpUntil(viewModel.NextSearchCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(4, service.Searches.Count);
            Assert.Equal("Search terms or mode changed. Start a new search.", viewModel.Status);

            var browse = Assert.IsType<Button>(view.FindName("BrowseSymbols"));
            Assert.Same(viewModel.BrowseCommand, browse.Command);
            PumpUntil(viewModel.BrowseCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(("", 0), service.Searches[4]);
            Assert.Equal("", viewModel.Query);
            Assert.Equal(2, picker.Items.Count);
            picker.SelectedItem = viewModel.Results[1];
            Assert.Equal("XALT", viewModel.SelectedTicker?.Exchange);
            PumpUntil(viewModel.NextSearchCommand.ExecuteAsync(), dispatcher);
            Assert.Equal(("", 2), service.Searches[5]);
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private static void VerifyTickerProgressVisibility()
    {
        var oldContext = SynchronizationContext.Current;
        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var service = new PendingMarketData();
        var viewModel = new TickerSearchPageViewModel(service,
            new SettingsPageViewModel(new TestSettingsStore(new AppSettings())), new TestBudget(), new TaskRunner(new UIDispatcher(dispatcher)));
        var view = new TickerSearchPageView { DataContext = viewModel };
        var host = new Window
        {
            Content = view,
            Width = 900,
            Height = 700,
            Left = -32000,
            Top = -32000,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        try
        {
            var cacheFinished = WhenBusyFinishes(viewModel);
            host.Show();
            host.UpdateLayout();
            PumpUntil(cacheFinished, dispatcher);
            var progress = Assert.IsType<ProgressBar>(view.FindName("TaskProgress"));
            Assert.False(progress.IsVisible);

            var search = viewModel.SearchCommand.ExecuteAsync();
            PumpUntil(service.Started.Task, dispatcher);
            host.UpdateLayout();
            Assert.True(progress.IsVisible);
            Assert.True(progress.IsIndeterminate);
            Assert.True(progress.ActualWidth > 0);
            Assert.True(progress.ActualHeight > 0);

            service.Result.SetException(new MarketDataException(
                MarketDataError.InvalidResponse, "Marketstack returned an invalid response (ticker records)."));
            PumpUntil(search, dispatcher);
            host.UpdateLayout();
            Assert.False(progress.IsVisible);
            var grid = Assert.IsType<Grid>(view.Content);
            var scroll = Assert.Single(grid.Children.OfType<ScrollViewer>());
            var status = Assert.IsType<TextBlock>(view.FindName("SearchOperationStatus"));
            Assert.Contains("Marketstack returned an invalid response (ticker records).", status.Text);
            Assert.True(status.IsVisible);
            var statusTop = status.TranslatePoint(new Point(0, 0), scroll).Y;
            Assert.True(statusTop >= 0 && statusTop + status.ActualHeight <= scroll.ActualHeight,
                $"Status is outside the visible viewport: top={statusTop}, height={status.ActualHeight}, viewport={scroll.ActualHeight}.");
        }
        finally
        {
            host.Close();
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private static void PumpUntil(Task task, Dispatcher dispatcher)
    {
        var wait = task.WaitAsync(TimeSpan.FromSeconds(5));
        var frame = new DispatcherFrame();
        _ = wait.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)),
            TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        wait.GetAwaiter().GetResult();
    }

    private sealed class TestBudget : IRequestBudget
    {
        public int Limit => 100;
        public Task<int> GetUsedAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class CachedUiMarketData : IMarketDataService
    {
        public int CacheReads { get; private set; }
        public int SearchCalls { get; private set; }

        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token)
        {
            CacheReads++;
            var ticker = useSample ? new Ticker("DEMO", "Synthetic", "SAMPLE") : new Ticker("MSFT", "Microsoft", "XNAS");
            MarketSnapshot<MarketPage<Ticker>> result = new(
                new MarketPage<Ticker>([ticker], 0, 1, 1),
                useSample ? "Synthetic sample" : "Marketstack v2", DateTimeOffset.UtcNow, !useSample);
            return Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(result);
        }

        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            SearchCalls++;
            throw new NotSupportedException();
        }
        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private sealed class BrowseUiMarketData : IMarketDataService
    {
        public int Calls { get; private set; }

        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) =>
            Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(null);

        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            Calls++;
            Assert.False(useSample);
            Assert.Equal("", query);
            if (Calls == 1 || offset > 0)
                throw new MarketDataException(MarketDataError.InvalidResponse,
                    "Marketstack returned an invalid response (ticker symbol).");
            return Task.FromResult(new MarketSnapshot<MarketPage<Ticker>>(
                new MarketPage<Ticker>([new("MSFT", "Microsoft", "XNAS"), new("MSFT", "Microsoft", "XALT")], 0, 2, 3),
                "Marketstack v2", DateTimeOffset.UtcNow, false));
        }

        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private sealed class SelectorMarketData : IMarketDataService
    {
        public List<(string Query, int Offset)> Searches { get; } = [];
        public List<(string Symbol, string? Exchange)> Histories { get; } = [];

        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) =>
            Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(null);

        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            Searches.Add((query, offset));
            Ticker[] items = offset == 0
                ? [new("MSFT", "Microsoft", "XNAS"), new("MSFT", "Microsoft", "XALT")]
                : [new("MNO", "Example", "XNAS")];
            return Task.FromResult(new MarketSnapshot<MarketPage<Ticker>>(
                new MarketPage<Ticker>(items, offset, items.Length, 4), "Sample", DateTimeOffset.UtcNow, false));
        }

        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token)
        {
            Histories.Add((symbol, exchange));
            return Task.FromResult(new MarketSnapshot<MarketPage<EodBar>>(
                new MarketPage<EodBar>([], 0, 0, 0), "Sample", DateTimeOffset.UtcNow, false));
        }
    }

    private sealed class PendingMarketData : IMarketDataService
    {
        public TaskCompletionSource<MarketSnapshot<MarketPage<Ticker>>> Result { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<MarketSnapshot<MarketPage<Ticker>>?> GetCachedCatalogAsync(bool useSample, CancellationToken token) =>
            Task.FromResult<MarketSnapshot<MarketPage<Ticker>>?>(null);

        public Task<MarketSnapshot<MarketPage<Ticker>>> SearchAsync(bool useSample, string query, int offset, bool refresh, CancellationToken token)
        {
            Started.SetResult();
            return Result.Task.WaitAsync(token);
        }

        public Task<MarketSnapshot<Ticker>> GetTickerAsync(bool useSample, string symbol, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();

        public Task<MarketSnapshot<MarketPage<EodBar>>> GetHistoryAsync(bool useSample, string symbol, string? exchange, DateOnly from, DateOnly to, int offset, bool refresh, CancellationToken token) =>
            throw new NotSupportedException();
    }
}
