namespace MarketDeskAI.Services.Models;

public sealed record AppSettings
{
    public const string DefaultStartupPageId = "dashboard";

    public string StartupPageId { get; init; } = DefaultStartupPageId;

    public bool UseSampleData { get; init; } = true;
}
