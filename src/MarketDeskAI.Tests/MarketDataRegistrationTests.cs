using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.Concurrency;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;
using Microsoft.Extensions.DependencyInjection;

namespace MarketDeskAI.Tests;

public sealed class MarketDataRegistrationTests
{
    [Fact]
    public void RegistrationsResolveViewModelWithSharedServiceAndBudget()
    {
        var services = new ServiceCollection();
        App.AddMarketDataServices(services);
        services.AddSingleton<ISettingsStore>(new TestSettingsStore(new AppSettings()));
        services.AddSingleton<TaskRunner>(TestTaskRunner.Create());
        services.AddSingleton<SettingsPageViewModel>();
        services.AddSingleton<TickerSearchPageViewModel>();
        using var provider = services.BuildServiceProvider(validateScopes: true);

        Assert.Same(provider.GetRequiredService<RequestBudget>(), provider.GetRequiredService<IRequestBudget>());
        Assert.Same(provider.GetRequiredService<MarketDataService>(), provider.GetRequiredService<IMarketDataService>());
        Assert.Same(provider.GetRequiredService<MarketDataService>(), provider.GetRequiredService<IReferenceDataService>());
        Assert.IsType<MarketstackClient>(provider.GetRequiredService<IMarketDataClient>());
        Assert.NotNull(provider.GetRequiredService<TickerSearchPageViewModel>());
    }

    [Fact]
    public void RegistrationsResolvePhaseThreePagesWithoutLoadingUserData()
    {
        var services = new ServiceCollection();
        App.AddMarketDataServices(services);
        services.AddSingleton<ISettingsStore>(new TestSettingsStore(new AppSettings()));
        services.AddSingleton<TaskRunner>(TestTaskRunner.Create());
        services.AddSingleton<ISaveCsvPicker>(new TestPicker());
        services.AddSingleton<SettingsPageViewModel>();
        services.AddTransient<WatchlistsPageViewModel>();
        services.AddTransient<PortfolioPageViewModel>();
        services.AddTransient<AlertsPageViewModel>();
        services.AddTransient<ComparePageViewModel>();
        services.AddTransient<ReferencePageViewModel>();
        services.AddTransient<DashboardPageViewModel>();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        Assert.NotNull(provider.GetRequiredService<WatchlistsPageViewModel>());
        Assert.NotNull(provider.GetRequiredService<PortfolioPageViewModel>());
        Assert.NotNull(provider.GetRequiredService<AlertsPageViewModel>());
        Assert.NotNull(provider.GetRequiredService<ComparePageViewModel>());
        Assert.NotNull(provider.GetRequiredService<ReferencePageViewModel>());
        Assert.NotNull(provider.GetRequiredService<DashboardPageViewModel>());
    }

    private sealed class TestPicker : ISaveCsvPicker { public string? PickPath() => null; }
}
