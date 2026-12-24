using System.Windows;
using System.Windows.Controls;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class PortfolioPageView : UserControl
{
    public PortfolioPageView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is PortfolioPageViewModel viewModel)
            await viewModel.InitializeAsync();
    }
}
