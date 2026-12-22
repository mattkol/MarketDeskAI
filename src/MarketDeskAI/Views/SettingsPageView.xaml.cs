using System.Windows.Controls;
using MarketDeskAI.Core.ViewModels;

namespace MarketDeskAI.Views;

public partial class SettingsPageView : UserControl
{
    public SettingsPageView()
    {
        InitializeComponent();
    }

    private async void SaveKey_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is not SettingsPageViewModel settings) return;
        var key = MarketstackKey.Password;
        MarketstackKey.Clear();
        await settings.SaveMarketstackKeyAsync(key);
    }

    private async void RemoveKey_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        MarketstackKey.Clear();
        if (DataContext is SettingsPageViewModel settings) await settings.DeleteMarketstackKeyAsync();
    }
}
