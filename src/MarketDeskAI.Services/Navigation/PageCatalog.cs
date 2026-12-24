namespace MarketDeskAI.Services.Navigation;

public static class PageCatalog
{
    public static IReadOnlyList<PageDefinition> All { get; } = Array.AsReadOnly(
    new PageDefinition[]
    {
        new("dashboard", "Dashboard", "A starting point for your market workspace."),
        new("market-overview", "Market Overview", "Market context and summary views."),
        new("ticker-search", "Ticker Search", "Find instruments and inspect their basic details."),
        new("watchlists", "Watchlists", "Organize instruments you want to follow."),
        new("portfolio", "Portfolio", "Track a local portfolio and its positions."),
        new("compare", "Compare", "Compare instruments side by side."),
        new("alerts", "Alerts", "Review and manage local price alerts."),
        new("reference-data", "Reference Data", "Explore cached exchanges and system currency and timezone data."),
        new("news", "News & Events", "Review market news and upcoming events."),
        new("assistant", "AI Assistant", "Explore optional assistant workflows."),
        new("data-sources", "Data Sources", "Configure market-data and AI providers."),
        new("settings", "Settings", "Adjust local application preferences.")
    });
}
