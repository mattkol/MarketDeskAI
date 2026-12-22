using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Core.Infrastructure.MarketData;
using MarketDeskAI.Core.Infrastructure.Security;
using MarketDeskAI.Core.Infrastructure.Settings;
using MarketDeskAI.Core.Navigation;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Dispatching;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Windows;

namespace MarketDeskAI;

public partial class App : System.Windows.Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((_, services) =>
            {
                services.AddSingleton<IUiDispatcher>(_ => new UIDispatcher(Dispatcher));
                services.AddSingleton<TaskRunner>();
                services.AddSingleton<ISettingsStore, JsonSettingsStore>();
                services.AddSingleton<ICredentialStore, WindowsDpapiCredentialStore>();
                services.AddSingleton<RequestBudget>();
                services.AddSingleton(_ => new System.Net.Http.HttpClient());
                services.AddSingleton<IMarketDataClient, MarketstackClient>();
                services.AddSingleton<SampleMarketDataClient>();
                services.AddSingleton<MarketDataService>();
                services.AddSingleton<INavigationService, NavigationService>();
                services.AddSingleton<SettingsPageViewModel>();
                services.AddSingleton<PageViewModel, DashboardPageViewModel>();
                services.AddSingleton<PageViewModel, MarketOverviewPageViewModel>();
                services.AddSingleton<PageViewModel, TickerSearchPageViewModel>();
                services.AddSingleton<PageViewModel, WatchlistsPageViewModel>();
                services.AddSingleton<PageViewModel, PortfolioPageViewModel>();
                services.AddSingleton<PageViewModel, ComparePageViewModel>();
                services.AddSingleton<PageViewModel, AlertsPageViewModel>();
                services.AddSingleton<PageViewModel, NewsEventsPageViewModel>();
                services.AddSingleton<PageViewModel, AiAssistantPageViewModel>();
                services.AddSingleton<PageViewModel, DataSourcesPageViewModel>();
                services.AddSingleton<PageViewModel>(provider =>
                    provider.GetRequiredService<SettingsPageViewModel>());
                services.AddSingleton<IPageViewModelFactory, PageViewModelFactory>();
                services.AddSingleton<ShellViewModel>();
                services.AddSingleton<MainWindow>();
            })
            .Build();

        await _host.StartAsync();

        var shellViewModel = _host.Services.GetRequiredService<ShellViewModel>();
        await shellViewModel.InitializeAsync();

        var mainWindow = _host.Services.GetRequiredService<MainWindow>();
        mainWindow.DataContext = shellViewModel;
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        base.OnExit(e);
    }
}
