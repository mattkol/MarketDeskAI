using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = e.NewValue as TickerSearchPageViewModel;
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
        if (e.PropertyName == nameof(TickerSearchPageViewModel.History)) UpdatePlots();
    }

    private void UpdatePlots()
    {
        PricePlot.Plot.Clear();
        VolumePlot.Plot.Clear();
        var bars = _viewModel?.History.OrderBy(x => x.Date).ToArray() ?? [];
        var prices = bars.Where(x => x.Close.HasValue).ToArray();
        var volumes = bars.Where(x => x.Volume.HasValue).ToArray();
        if (prices.Length > 0) PricePlot.Plot.Add.Scatter(prices.Select(x => x.Date.DateTime.ToOADate()).ToArray(), prices.Select(x => (double)x.Close!.Value).ToArray());
        if (volumes.Length > 0) VolumePlot.Plot.Add.Scatter(volumes.Select(x => x.Date.DateTime.ToOADate()).ToArray(), volumes.Select(x => (double)x.Volume!.Value).ToArray());
        PricePlot.Plot.Axes.DateTimeTicksBottom();
        VolumePlot.Plot.Axes.DateTimeTicksBottom();
        PricePlot.Refresh();
        VolumePlot.Refresh();
    }
}
