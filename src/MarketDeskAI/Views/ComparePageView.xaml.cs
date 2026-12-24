using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class ComparePageView : UserControl
{
    private ComparePageViewModel? _viewModel;
    public ComparePageView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = e.NewValue as ComparePageViewModel;
        if (IsLoaded && _viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
        UpdatePlots();
    }
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
        UpdatePlots();
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
    }
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ComparePageViewModel.ChartSeries)) UpdatePlots();
    }
    private void OnPlotMouseWheel(object sender, MouseWheelEventArgs e) => e.Handled = true;
    private void UpdatePlots()
    {
        PricePlot.Plot.Clear();
        VolumePlot.Plot.Clear();
        foreach (var series in _viewModel?.ChartSeries ?? [])
        {
            var dates = series.Points.Select(point => point.Date.ToDateTime(TimeOnly.MinValue).ToOADate()).ToArray();
            var price = PricePlot.Plot.Add.Scatter(dates, series.Points.Select(point => (double)point.Normalized).ToArray());
            price.LegendText = $"{series.Symbol} ({series.Exchange})";
            if (series.Points.Any(point => point.Volume.HasValue))
            {
                var line = VolumePlot.Plot.Add.Scatter(dates,
                    series.Points.Select(point => point.Volume.HasValue ? (double)point.Volume.Value : double.NaN).ToArray());
                line.LegendText = $"{series.Symbol} ({series.Exchange})";
            }
        }
        PricePlot.Plot.Axes.DateTimeTicksBottom();
        VolumePlot.Plot.Axes.DateTimeTicksBottom();
        PricePlot.Plot.ShowLegend();
        VolumePlot.Plot.ShowLegend();
        PricePlot.Plot.Axes.AutoScale();
        VolumePlot.Plot.Axes.AutoScale();
        PricePlot.Refresh();
        VolumePlot.Refresh();
    }
}
