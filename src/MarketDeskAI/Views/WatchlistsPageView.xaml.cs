using System.Windows;
using System.Windows.Controls;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class WatchlistsPageView : UserControl
{
    public WatchlistsPageView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is WatchlistsPageViewModel viewModel)
            await viewModel.InitializeAsync();
    }
}
