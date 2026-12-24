using System.Windows;
using System.Windows.Controls;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class AlertsPageView : UserControl
{
    public AlertsPageView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is AlertsPageViewModel viewModel)
            await viewModel.RefreshAsync();
    }
}
