using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.Infrastructure.MarketData;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class MarketstackClientTests
{
    [Fact]
    public async Task MapsSearchDetailAndHistoryFromV2Responses()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        using var fixture = new Fixture(
            """{"pagination":{"limit":100,"offset":0,"count":1,"total":1},"data":[{"ticker":"ABC","name":"Acme","stock_exchange":{"mic":"XNAS"}}]}""",
            """{"symbol":"ABC","name":"Acme","sector":"Technology","stock_exchange":{"mic":"XNAS"}}""",
            $$"""{"pagination":{"limit":100,"offset":0,"count":1,"total":1},"data":[{"symbol":"ABC","exchange":"XNAS","date":"{{today:yyyy-MM-dd}}T00:00:00+00:00","open":10,"high":12,"low":9,"close":11,"volume":1000,"price_currency":"USD"}]}""");
        var client = fixture.Client;
        var search = await client.SearchAsync("Acme", 0, default);
        var detail = await client.GetTickerAsync("ABC", default);
        var history = await client.GetHistoryAsync("ABC", "XNAS", today.AddDays(-10), today, 0, default);
        Assert.Equal("ABC", Assert.Single(search.Items).Symbol);
        Assert.Equal("XNAS", search.Items[0].Exchange);
        Assert.Equal("Technology", detail.Sector);
        Assert.Equal(11m, Assert.Single(history.Items).Close);
        Assert.Equal("USD", history.Items[0].Currency);
        Assert.Equal(3, fixture.Handler.Calls);
        Assert.Equal(3, await fixture.Budget.GetUsedAsync());
        Assert.Contains("/v2/tickerslist?", fixture.Handler.Paths[0]);
        Assert.Contains("/v2/tickers/ABC?", fixture.Handler.Paths[1]);
        Assert.Contains("/v2/eod?", fixture.Handler.Paths[2]);
        Assert.Contains("exchange=XNAS", fixture.Handler.Paths[2]);
    }

    [Fact]
    public async Task HistoryRejectsMismatchedExchange()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        using var fixture = new Fixture(
            $$"""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"symbol":"ABC","exchange":"XNYS","date":"{{today:yyyy-MM-dd}}T00:00:00Z","close":11}]}""");
        var ex = await Assert.ThrowsAsync<MarketDataException>(() => fixture.Client.GetHistoryAsync("ABC", "XNAS", today.AddDays(-10), today, 0, default));
        Assert.Equal(MarketDataError.InvalidResponse, ex.Error);
    }

    [Fact]
    public async Task PaginationRequiresSeparateCalls()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":2},"data":[{"ticker":"ONE","name":"One"}]}""",
            """{"pagination":{"offset":1,"count":1,"total":2},"data":[{"ticker":"TWO","name":"Two"}]}""");
        var first = await fixture.Client.SearchAsync("o", 0, default);
        Assert.True(first.HasNext);
        Assert.Equal(1, fixture.Handler.Calls);
        var second = await fixture.Client.SearchAsync("o", first.Offset + first.Count, default);
        Assert.False(second.HasNext);
        Assert.Equal("TWO", Assert.Single(second.Items).Symbol);
        Assert.Contains("offset=1", fixture.Handler.Paths[1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":{"code":101,"type":"invalid_access_key"}}""", MarketDataError.InvalidCredential)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":105,"type":"function_access_restricted"}}""", MarketDataError.PlanRestriction)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"code":429,"type":"rate_limit_reached"}}""", MarketDataError.RateLimit)]
    [InlineData(HttpStatusCode.TooManyRequests, """{"error":{"code":104,"type":"usage_limit_reached"}}""", MarketDataError.QuotaExhausted)]
    [InlineData(HttpStatusCode.OK, """{"error":{"code":101,"type":"invalid_access_key"}}""", MarketDataError.InvalidCredential)]
    public async Task ProviderErrorsAreTypedAndNeverExposeKey(HttpStatusCode status, string body, MarketDataError expected)
    {
        using var fixture = new Fixture();
        fixture.Handler.Responses.Enqueue(new HttpResponseMessage(status) { Content = new StringContent(body) });
        var ex = await Assert.ThrowsAsync<MarketDataException>(() => fixture.Client.SearchAsync("A", 0, default));
        Assert.Equal(expected, ex.Error);
        Assert.DoesNotContain("synthetic-key", ex.ToString());
        Assert.Equal(1, await fixture.Budget.GetUsedAsync());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"pagination":{"offset":0,"count":2,"total":2},"data":[]}""")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"name":"No ticker"}]}""")]
    public async Task MalformedResponsesAreRejected(string response)
    {
        using var fixture = new Fixture(response);
        var ex = await Assert.ThrowsAsync<MarketDataException>(() => fixture.Client.SearchAsync("A", 0, default));
        Assert.Equal(MarketDataError.InvalidResponse, ex.Error);
    }

    [Fact]
    public async Task CancellationIsPropagatedAndDoesNotSend()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Client.SearchAsync("A", 0, cancellation.Token));
        Assert.Equal(0, fixture.Handler.Calls);
        Assert.Equal(0, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task MissingCredentialPreventsBudgetUseAndNetworkAccess()
    {
        using var fixture = new Fixture();
        using var http = new HttpClient(fixture.Handler, disposeHandler: false);
        var client = new MarketstackClient(http, new FakeCredentials(null), fixture.Budget);
        var ex = await Assert.ThrowsAsync<MarketDataException>(() => client.SearchAsync("A", 0, default));
        Assert.Equal(MarketDataError.MissingCredential, ex.Error);
        Assert.Equal(0, fixture.Handler.Calls);
        Assert.Equal(0, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task CancellationDuringTransportStillCountsTheReservedRequest()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var budget = new RequestBudget(Path.Combine(directory, "budget.json"));
            using var handler = new WaitingHandler();
            using var http = new HttpClient(handler);
            var client = new MarketstackClient(http, new FakeCredentials(), budget);
            using var cancellation = new CancellationTokenSource();
            var pending = client.SearchAsync("A", 0, cancellation.Token);
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(1, await budget.GetUsedAsync());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ExhaustedLocalBudgetBlocksRequest()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < RequestBudget.MonthlyLimit; i++) await fixture.Budget.ReserveAsync(default);
        var ex = await Assert.ThrowsAsync<MarketDataException>(() => fixture.Client.SearchAsync("A", 0, default));
        Assert.Equal(MarketDataError.QuotaExhausted, ex.Error);
        Assert.Equal(0, fixture.Handler.Calls);
    }

    [Fact]
    public async Task CacheHitsAvoidRequestsAndRefreshIsExplicit()
    {
        const string response = """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"ABC","name":"Acme"}]}""";
        using var fixture = new Fixture(response, response);
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        await service.SearchAsync(false, "abc", 0, false, default);
        await service.SearchAsync(false, "abc", 0, false, default);
        Assert.Equal(1, fixture.Handler.Calls);
        await service.SearchAsync(false, "abc", 0, true, default);
        Assert.Equal(2, fixture.Handler.Calls);
        var sample = await service.SearchAsync(true, "DEMO", 0, false, default);
        Assert.Equal("Synthetic sample", sample.Source);
        Assert.Equal(2, fixture.Handler.Calls);
    }

    [Fact]
    public async Task FailedRefreshLeavesCachedResultsAvailable()
    {
        const string response = """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"ABC","name":"Acme"}]}""";
        using var fixture = new Fixture(response);
        fixture.Handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        await service.SearchAsync(false, "abc", 0, false, default);
        await Assert.ThrowsAsync<MarketDataException>(() => service.SearchAsync(false, "abc", 0, true, default));
        var cached = await service.SearchAsync(false, "abc", 0, false, default);
        Assert.Equal("ABC", Assert.Single(cached.Data.Items).Symbol);
        Assert.Equal(2, fixture.Handler.Calls);
    }

    [Fact]
    public async Task OldCachedDataIsMarkedStaleWithoutRefreshing()
    {
        const string response = """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"ABC","name":"Acme"}]}""";
        using var fixture = new Fixture(response);
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        await service.SearchAsync(false, "abc", 0, false, default);
        var path = Assert.Single(Directory.GetFiles(fixture.CacheDirectory));
        var cachedJson = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        cachedJson["RetrievedAt"] = DateTimeOffset.UtcNow.AddDays(-2);
        await File.WriteAllTextAsync(path, cachedJson.ToJsonString());
        var cached = await service.SearchAsync(false, "abc", 0, false, default);
        Assert.True(cached.IsStale);
        Assert.Equal(1, fixture.Handler.Calls);
    }

    [Fact]
    public async Task OfflineTickerWorkflowDoesNotUseLiveClient()
    {
        using var fixture = new Fixture();
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget);
        await viewModel.SearchCommand.ExecuteAsync();
        viewModel.SelectedTicker = Assert.Single(viewModel.Results);
        await viewModel.DetailCommand.ExecuteAsync();
        await viewModel.HistoryCommand.ExecuteAsync();
        Assert.Equal("DEMO", viewModel.Detail!.Symbol);
        Assert.NotEmpty(viewModel.History);
        Assert.Contains("Synthetic sample", viewModel.HistoryStatus);
        Assert.Equal(0, fixture.Handler.Calls);
        Assert.Equal(0, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task SharedLedgerSerializesReservationsAcrossInstances()
    {
        var directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "budget.json");
            var first = new RequestBudget(path);
            var second = new RequestBudget(path);
            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? first : second).ReserveAsync(default)));
            Assert.Equal(20, await first.GetUsedAsync());
        }
        finally { Directory.Delete(directory, true); }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "MarketDeskAI-tests", Guid.NewGuid().ToString("N"));
        public Handler Handler { get; } = new();
        public RequestBudget Budget { get; }
        public MarketstackClient Client { get; }
        public string CacheDirectory => Path.Combine(_directory, "cache");

        public Fixture(params string[] responses)
        {
            Directory.CreateDirectory(_directory);
            foreach (var response in responses)
                Handler.Responses.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") });
            Budget = new RequestBudget(Path.Combine(_directory, "budget.json"));
            Client = new MarketstackClient(new HttpClient(Handler), new FakeCredentials(), Budget);
        }

        public void Dispose()
        {
            Handler.Dispose();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        public Queue<HttpResponseMessage> Responses { get; } = new();
        public List<string> Paths { get; } = [];
        public int Calls => Paths.Count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Paths.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(Responses.Dequeue());
        }
    }

    private sealed class WaitingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The delay should have been cancelled.");
        }
    }

    private sealed class FakeCredentials(string? key = "synthetic-key") : ICredentialStore
    {
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(key);
        }
        public Task SaveAsync(string name, string secret, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
