using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class TickerSearchPageView : UserControl
{
    private TickerSearchPageViewModel? _viewModel;

    public TickerSearchPageView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
        Loaded += OnLoaded;
        SizeChanged += OnViewSizeChanged;
        SymbolPicker.DropDownOpened += OnSymbolDropDownOpened;
    }

    private async void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = e.NewValue as TickerSearchPageViewModel;
        if (IsLoaded && _viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelChanged;
            await _viewModel.InitializeCatalogAsync();
        }
        UpdatePlots();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
        ConfigureSymbolPopup();
        UpdatePlots();
        if (_viewModel is not null) await _viewModel.InitializeCatalogAsync();
    }

    private void OnSymbolDropDownOpened(object? sender, EventArgs e) => ConfigureSymbolPopup();

    private void OnPlotMouseWheel(object sender, MouseWheelEventArgs e) => e.Handled = true;

    private void OnViewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SymbolPicker.IsDropDownOpen) ConfigureSymbolPopup();
    }

    private void ConfigureSymbolPopup()
    {
        SymbolPicker.ApplyTemplate();
        if (SymbolPicker.Template.FindName("PART_Popup", SymbolPicker) is not Popup popup) return;
        // WPF's default placement follows the system menu handedness and can overlap the sidebar.
        popup.Placement = PlacementMode.Custom;
        popup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
        [
            new CustomPopupPlacement(new Point(0, targetSize.Height), PopupPrimaryAxis.Vertical),
            new CustomPopupPlacement(new Point(0, -popupSize.Height), PopupPrimaryAxis.Vertical)
        ];
        if (popup.Child is FrameworkElement content)
        {
            var availableWidth = ActualWidth - SymbolPicker.TranslatePoint(new Point(), this).X;
            content.MaxWidth = Math.Max(SymbolPicker.ActualWidth, availableWidth);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TickerSearchPageViewModel.History)) UpdatePlots();
    }

    private void UpdatePlots()
    {
        PricePlot.Plot.Clear();
        VolumePlot.Plot.Clear();
        var chart = HistoryChartData.FromHistory(_viewModel?.History ?? []);
        PriceChartMessage.Text = chart.PriceMessage;
        VolumeChartMessage.Text = chart.VolumeMessage;
        PricePlot.Visibility = chart.Candles.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        VolumePlot.Visibility = chart.Volumes.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (chart.Candles.Length > 0)
        {
            var candles = PricePlot.Plot.Add.Candlestick(chart.Candles);
            candles.RisingColor = ScottPlot.Color.FromHex("#059669");
            candles.FallingColor = ScottPlot.Color.FromHex("#DC2626");
        }
        if (chart.Volumes.Length > 0) VolumePlot.Plot.Add.Bars(chart.Volumes);
        PricePlot.Plot.Axes.DateTimeTicksBottom();
        VolumePlot.Plot.Axes.DateTimeTicksBottom();
        PricePlot.Plot.YLabel(chart.PriceAxisLabel);
        VolumePlot.Plot.YLabel("Volume");
        PricePlot.Plot.XLabel("Date (as reported)");
        VolumePlot.Plot.XLabel("Date (as reported)");
        PricePlot.Plot.Axes.Left.MinimumSize = 110;
        VolumePlot.Plot.Axes.Left.MinimumSize = 110;
        if (chart.Candles.Length > 0) PricePlot.Plot.Axes.AutoScale();
        if (chart.Volumes.Length > 0) VolumePlot.Plot.Axes.AutoScale();
        var positions = chart.Candles.Select(candle => candle.DateTime.ToOADate())
            .Concat(chart.Volumes.Select(bar => bar.Position)).ToArray();
        if (positions.Length > 0)
        {
            var left = positions.Min() - 0.75;
            var right = positions.Max() + 0.75;
            PricePlot.Plot.Axes.SetLimitsX(left, right);
            VolumePlot.Plot.Axes.SetLimitsX(left, right);
        }
        PricePlot.Refresh();
        VolumePlot.Refresh();
    }
}
