using System.Windows;
using System.Windows.Controls;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class DashboardPageView : UserControl
{
    public DashboardPageView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is DashboardPageViewModel viewModel)
            await viewModel.RefreshAsync();
    }
}
