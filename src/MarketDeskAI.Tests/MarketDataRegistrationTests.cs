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
        Assert.IsType<MarketstackClient>(provider.GetRequiredService<IMarketDataClient>());
        Assert.NotNull(provider.GetRequiredService<TickerSearchPageViewModel>());
    }
}
