namespace MarketDeskAI.Services.Models;

public sealed class LocalWorkspaceConflictException(string message) : InvalidOperationException(message);
