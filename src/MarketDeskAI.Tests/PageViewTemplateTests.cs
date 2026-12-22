using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using MarketDeskAI;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Views;

namespace MarketDeskAI.Tests;

public sealed class PageViewTemplateTests
{
    [Fact]
    public void MainWindowTemplates_MapEveryPageViewModelToItsDedicatedView()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();
                var window = new MainWindow();
                var templates = window.Resources.Values
                    .OfType<DataTemplate>()
                    .Where(template => template.DataType is Type)
                    .ToDictionary(template => (Type)template.DataType);
                var expectedViews = new Dictionary<Type, Type>
                {
                    [typeof(DashboardPageViewModel)] = typeof(DashboardPageView),
                    [typeof(MarketOverviewPageViewModel)] = typeof(MarketOverviewPageView),
                    [typeof(TickerSearchPageViewModel)] = typeof(TickerSearchPageView),
                    [typeof(WatchlistsPageViewModel)] = typeof(WatchlistsPageView),
                    [typeof(PortfolioPageViewModel)] = typeof(PortfolioPageView),
                    [typeof(ComparePageViewModel)] = typeof(ComparePageView),
                    [typeof(AlertsPageViewModel)] = typeof(AlertsPageView),
                    [typeof(NewsEventsPageViewModel)] = typeof(NewsEventsPageView),
                    [typeof(AiAssistantPageViewModel)] = typeof(AiAssistantPageView),
                    [typeof(DataSourcesPageViewModel)] = typeof(DataSourcesPageView),
                    [typeof(SettingsPageViewModel)] = typeof(SettingsPageView)
                };

                Assert.Equal(expectedViews.Count, templates.Count);
                foreach (var (viewModelType, viewType) in expectedViews)
                {
                    Assert.True(
                        templates.TryGetValue(viewModelType, out var template),
                        $"No DataTemplate is registered for {viewModelType.Name}.");
                    Assert.IsType(viewType, template!.LoadContent());
                }

                window.Close();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
