using System.Windows;
using System.Windows.Controls;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class ReferencePageView : UserControl
{
    public ReferencePageView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is ReferencePageViewModel viewModel)
            await viewModel.RefreshAsync();
    }
}
