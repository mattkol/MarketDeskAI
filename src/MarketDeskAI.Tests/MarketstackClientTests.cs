using System.Net;
using System.Net.Http;
using System.Text;
using MarketDeskAI.Core.Abstractions;
using MarketDeskAI.Core.ViewModels;
using MarketDeskAI.Services.Abstractions;
using MarketDeskAI.Services.MarketData;
using MarketDeskAI.Services.Models;

namespace MarketDeskAI.Tests;

public sealed class MarketstackClientTests
{
    [Fact]
    public async Task CompareHandlesMockedMarketstackEodWithoutCurrencyUsingExplicitRequests()
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));
        using var fixture = new Fixture(
            $$"""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"symbol":"AAPL","exchange":"XNAS","date":"{{date:yyyy-MM-dd}}T00:00:00Z","close":100,"volume":1000}]}""",
            $$"""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"symbol":"MSFT","exchange":"XNAS","date":"{{date:yyyy-MM-dd}}T00:00:00Z","close":200,"volume":2000}]}""");
        var market = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var page = new ComparePageViewModel(market, settings, TestTaskRunner.Create(), new TestPicker(), new NoopAlerts(), fixture.Budget)
        {
            Listings = "AAPL@XNAS, MSFT@XNAS"
        };
        await page.CheckUsageCommand.ExecuteAsync();
        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(2, page.Results.Count);
        Assert.All(page.Results, item =>
        {
            Assert.Equal("Unknown", item.CurrencyDisplay);
            Assert.Equal(100m, Assert.Single(item.Points).Normalized);
        });
        Assert.Contains("currency consistency cannot be verified", page.CurrencyStatus);
        Assert.Equal(2, fixture.Handler.Calls);
        Assert.Equal(2, await fixture.Budget.GetUsedAsync());

        await page.CheckUsageCommand.ExecuteAsync();
        await page.CompareCommand.ExecuteAsync();
        Assert.Equal(2, page.Results.Count);
        Assert.Equal(2, fixture.Handler.Calls);
    }

    [Fact]
    public async Task MapsDocumentedReferencePagesAndReservesOneRequestPerCall()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"mic":"XNAS","name":"Fixture Exchange","acronym":"FX","country":"US","city":"New York"}]}""",
            """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"code":"USD","name":"US Dollar","symbol":"$","symbol_native":"$"}]}""",
            """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"timezone":"America/New_York","abbr":"EST","abbr_dst":"EDT"}]}""");
        var exchange = Assert.Single((await fixture.Client.GetReferenceAsync(ReferenceCategory.Exchanges, 0, default)).Items);
        var currency = Assert.Single((await fixture.Client.GetReferenceAsync(ReferenceCategory.Currencies, 0, default)).Items);
        var zone = Assert.Single((await fixture.Client.GetReferenceAsync(ReferenceCategory.Timezones, 0, default)).Items);
        Assert.Equal("XNAS", exchange.Code);
        Assert.Contains("Country: US", exchange.Details);
        Assert.Equal("USD", currency.Code);
        Assert.Contains("Native symbol: $", currency.Details);
        Assert.Equal("America/New_York", zone.Code);
        Assert.Contains("EDT", zone.Details);
        Assert.Contains("/v2/exchanges?", fixture.Handler.Paths[0]);
        Assert.Contains("/v2/currencies?", fixture.Handler.Paths[1]);
        Assert.Contains("/v2/timezones?", fixture.Handler.Paths[2]);
        Assert.Equal(3, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task ReferencePagesAreExplicitCachedStaleAndIsolatedFromSampleMode()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":2},"data":[{"mic":"XNAS","name":"One"}]}""",
            """{"pagination":{"offset":1,"count":1,"total":2},"data":[{"mic":"XNYS","name":"Two"}]}""");
        var clock = new TestClock { Now = DateTimeOffset.UtcNow };
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory, clock);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var page = new ReferencePageViewModel(service, settings, TestTaskRunner.Create(), service, fixture.Budget);
        await page.RefreshAsync();
        await page.CachedProviderCommand.ExecuteAsync();
        Assert.Contains("No cached", page.Status);
        Assert.Equal(0, fixture.Handler.Calls);
        await page.LoadProviderCommand.ExecuteAsync();
        Assert.Equal("XNAS", Assert.Single(page.Results).Code);
        Assert.Contains("More provider pages", page.Status);
        await page.NextProviderCommand.ExecuteAsync();
        Assert.Equal("XNYS", Assert.Single(page.Results).Code);
        Assert.Equal(2, fixture.Handler.Calls);

        clock.Now = clock.Now.AddHours(25);
        var reopened = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory, clock);
        var again = new ReferencePageViewModel(reopened, settings, TestTaskRunner.Create(), reopened, fixture.Budget);
        await again.CachedProviderCommand.ExecuteAsync();
        Assert.Equal("XNAS", Assert.Single(again.Results).Code);
        Assert.Contains("stale", again.Status);
        await again.NextProviderCommand.ExecuteAsync();
        Assert.Equal("XNYS", Assert.Single(again.Results).Code);
        await again.PreviousProviderCommand.ExecuteAsync();
        Assert.Equal("XNAS", Assert.Single(again.Results).Code);
        Assert.Equal(2, fixture.Handler.Calls);
        settings.UseSampleData = true;
        await again.LoadProviderCommand.ExecuteAsync();
        Assert.Empty(again.Results);
        Assert.Contains("Switch to Marketstack mode", again.Status);
        Assert.Equal(2, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task InvalidReferenceRecordsAndChangedEmptyPaginationAreRejected()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"name":"Missing MIC"}]}""",
            """{"pagination":{"offset":0,"count":0,"total":1},"data":[]}""");
        var first = await Assert.ThrowsAsync<MarketDataException>(() =>
            fixture.Client.GetReferenceAsync(ReferenceCategory.Exchanges, 0, default));
        var second = await Assert.ThrowsAsync<MarketDataException>(() =>
            fixture.Client.GetReferenceAsync(ReferenceCategory.Currencies, 0, default));
        Assert.Equal(MarketDataError.InvalidResponse, first.Error);
        Assert.Equal(MarketDataError.InvalidResponse, second.Error);
    }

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
    public async Task HistoryPreservesEachProviderCurrencyWithoutInferringFromListing()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        using var fixture = new Fixture(
            $$"""{"pagination":{"limit":100,"offset":0,"count":3,"total":3},"data":[{"symbol":"MSFT","exchange":"XNAS","date":"{{today:yyyy-MM-dd}}","close":100,"price_currency":"USD"},{"symbol":"MSFT","exchange":"XNAS","date":"{{today.AddDays(-1):yyyy-MM-dd}}","close":100,"price_currency":"EUR"},{"symbol":"MSFT","exchange":"XNAS","date":"{{today.AddDays(-2):yyyy-MM-dd}}","close":100}]}""");
        var history = await fixture.Client.GetHistoryAsync("MSFT", "XNAS", today.AddDays(-2), today, 0, default);
        Assert.Equal(new[] { "USD", "EUR", null }, history.Items.Select(item => item.Currency));
    }

    [Fact]
    public async Task SearchMapsDocumentedV2TickerAndExchangeShape()
    {
        using var fixture = new Fixture(
            """{"pagination":{"limit":100,"offset":0,"count":1,"total":1},"data":[{"name":"Microsoft Corporation","ticker":"MSFT","has_intraday":true,"has_eod":true,"stock_exchange":{"name":"Sample exchange","mic":"XNAS","date_expiry":{"date":"9999-12-31 23:59:59","timezone_type":3,"timezone":"UTC"}}}]}""");

        var result = await fixture.Client.SearchAsync("MSFT", 0, default);

        Assert.Equal("MSFT", Assert.Single(result.Items).Symbol);
        Assert.Equal("XNAS", result.Items[0].Exchange);
    }

    [Theory]
    [InlineData("""{"ticker":"MSFT"}""")]
    [InlineData("""{"ticker":"MSFT","name":null}""")]
    [InlineData("""{"ticker":"MSFT","name":""}""")]
    [InlineData("""{"ticker":"MSFT","name":"  "}""")]
    [InlineData("""{"ticker":"MSFT","stock_exchange":{}}""")]
    public async Task SearchAcceptsTickerWithoutName(string record)
    {
        using var fixture = new Fixture(
            $$"""{"pagination":{"offset":0,"count":1,"total":1},"data":[{{record}}]}""");

        var result = await fixture.Client.SearchAsync("MSFT", 0, default);

        var ticker = Assert.Single(result.Items);
        Assert.Equal("MSFT", ticker.Symbol);
        Assert.Equal("Name unavailable", ticker.Name);
        Assert.Null(ticker.Exchange);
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

    [Fact]
    public async Task BrowseUsesCachedPagesAndExplicitlyCountsProviderRequests()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":2},"data":[{"ticker":"ONE","name":"One","stock_exchange":{"mic":"XNAS"}}]}""",
            """{"pagination":{"offset":1,"count":1,"total":2},"data":[{"ticker":"TWO","name":"Two","stock_exchange":{"mic":"XNYS"}}]}""",
            """{"pagination":{"offset":0,"count":1,"total":2},"data":[{"ticker":"ONE","name":"One","stock_exchange":{"mic":"XNAS"}}]}""");
        var clock = new TestClock { Now = DateTimeOffset.UtcNow };
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory, clock);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create());

        Assert.Empty(viewModel.Results);
        Assert.Equal(0, fixture.Handler.Calls);
        await viewModel.BrowseCommand.ExecuteAsync();
        Assert.Equal("ONE", Assert.Single(viewModel.Results).Symbol);
        Assert.Equal("", viewModel.Query);
        Assert.Contains("Browse symbols; 1 of 2 results.", viewModel.SearchStatus);
        Assert.True(viewModel.SearchHasNext);
        Assert.Equal(1, fixture.Handler.Calls);
        Assert.Contains("/v2/tickerslist?limit=100&offset=0&", fixture.Handler.Paths[0]);
        Assert.DoesNotContain("search=", fixture.Handler.Paths[0]);

        await viewModel.NextSearchCommand.ExecuteAsync();
        Assert.Equal("TWO", Assert.Single(viewModel.Results).Symbol);
        Assert.Equal("XNYS", viewModel.Results[0].Exchange);
        Assert.Equal(2, fixture.Handler.Calls);
        Assert.Contains("offset=1", fixture.Handler.Paths[1]);

        clock.Now = clock.Now.AddHours(25);
        await viewModel.BrowseCommand.ExecuteAsync();
        Assert.Contains("stale; refresh manually", viewModel.SearchStatus);
        Assert.Equal(2, fixture.Handler.Calls);
        await viewModel.RefreshSearchCommand.ExecuteAsync();
        Assert.Equal(3, fixture.Handler.Calls);
        Assert.Equal(3, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task BrowseInSampleModeShowsOnlySyntheticSymbolsWithoutRequests()
    {
        using var fixture = new Fixture();
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create());

        await viewModel.BrowseCommand.ExecuteAsync();

        Assert.Equal(new[] { "DEMO", "EXAMPLE" }, viewModel.Results.Select(ticker => ticker.Symbol));
        Assert.Contains("Synthetic sample", viewModel.SearchStatus);
        Assert.Equal(0, fixture.Handler.Calls);
        Assert.Equal(0, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task CachedCatalogRestoresAfterRestartWithoutRequestsAndRetainsPagination()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":2},"data":[{"ticker":"ONE","name":"One","stock_exchange":{"mic":"XNAS"}}]}""",
            """{"pagination":{"offset":1,"count":1,"total":2},"data":[{"ticker":"TWO","name":"Two","stock_exchange":{"mic":"XNYS"}}]}""");
        var clock = new TestClock { Now = DateTimeOffset.UtcNow };
        var firstService = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory, clock);
        await firstService.SearchAsync(false, "", 0, false, default);
        await firstService.SearchAsync(false, "", 1, false, default);
        Assert.Equal(2, fixture.Handler.Calls);
        clock.Now = clock.Now.AddHours(25);

        var reopenedService = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory, clock);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(reopenedService, settings, fixture.Budget, TestTaskRunner.Create()) { Query = "KEEP" };
        await viewModel.InitializeCatalogAsync();

        Assert.Equal("KEEP", viewModel.Query);
        Assert.Equal("ONE", Assert.Single(viewModel.Results).Symbol);
        Assert.Equal("XNAS", viewModel.Results[0].Exchange);
        Assert.Contains("stale; refresh manually", viewModel.SearchStatus);
        Assert.True(viewModel.SearchHasNext);
        Assert.Equal(2, fixture.Handler.Calls);
        Assert.Equal(2, await fixture.Budget.GetUsedAsync());

        await viewModel.NextSearchCommand.ExecuteAsync();
        Assert.Equal("TWO", Assert.Single(viewModel.Results).Symbol);
        Assert.Equal("KEEP", viewModel.Query);
        Assert.Equal(2, fixture.Handler.Calls);
        Assert.Equal(2, await fixture.Budget.GetUsedAsync());
    }

    [Fact]
    public async Task MissingCatalogCacheNeverRequestsProviderOrUsesOtherMode()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"ONE","name":"One"}]}""");
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        await service.SearchAsync(false, "", 0, false, default);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create());

        await viewModel.InitializeCatalogAsync();

        Assert.Empty(viewModel.Results);
        Assert.Contains("Select Browse symbols", viewModel.SearchStatus);
        Assert.Equal(1, fixture.Handler.Calls);
        Assert.Equal(1, await fixture.Budget.GetUsedAsync());

        await viewModel.BrowseCommand.ExecuteAsync();
        var sample = await service.GetCachedCatalogAsync(true, default);
        var live = await service.GetCachedCatalogAsync(false, default);
        Assert.Equal(new[] { "DEMO", "EXAMPLE" }, sample!.Data.Items.Select(ticker => ticker.Symbol));
        Assert.Equal("ONE", Assert.Single(live!.Data.Items).Symbol);
        Assert.Equal(1, fixture.Handler.Calls);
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
    [InlineData("not json", "JSON")]
    [InlineData("null", "pagination fields")]
    [InlineData("[]", "pagination fields")]
    [InlineData("{}", "pagination fields")]
    [InlineData("""{"pagination":{"offset":"bad","count":0,"total":0},"data":[]}""", "pagination fields")]
    [InlineData("""{"pagination":{"offset":0,"count":2,"total":2},"data":[]}""", "pagination counts")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":{}}""", "ticker records")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[null]}""", "ticker record shape")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"name":"No ticker"}]}""", "ticker symbol")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"name":"synthetic-key"}]}""", "ticker symbol")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":42}]}""", "ticker symbol")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"  "}]}""", "ticker symbol")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"synthetic-key","name":42}]}""", "ticker name")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"MSFT","stock_exchange":{"mic":42}}]}""", "ticker exchange MIC")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"MSFT","sector":42}]}""", "ticker sector")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"MSFT","industry":42}]}""", "ticker industry")]
    public async Task MalformedResponsesAreRejected(string response, string responsePart)
    {
        using var fixture = new Fixture(response);
        var ex = await Assert.ThrowsAsync<MarketDataException>(() => fixture.Client.SearchAsync("A", 0, default));
        Assert.Equal(MarketDataError.InvalidResponse, ex.Error);
        Assert.Contains(responsePart, ex.Message);
        Assert.DoesNotContain("synthetic-key", ex.Message);
        Assert.DoesNotContain("No ticker", ex.Message);
    }

    [Theory]
    [InlineData("not json", "JSON")]
    [InlineData("""{"pagination":{"offset":"bad","count":0,"total":0},"data":[]}""", "pagination fields")]
    [InlineData("""{"pagination":{"offset":0,"count":2,"total":2},"data":[]}""", "pagination counts")]
    [InlineData("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"name":"synthetic-key"}]}""", "ticker symbol")]
    public async Task SearchShowsSafeInvalidResponseDetailInStatus(string response, string responsePart)
    {
        using var fixture = new Fixture(response);
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create())
        {
            Query = "MSFT"
        };

        await viewModel.SearchCommand.ExecuteAsync();

        Assert.Contains($"Marketstack returned an invalid response ({responsePart}).", viewModel.Status);
        Assert.DoesNotContain("synthetic-key", viewModel.Status);
        Assert.Equal(1, fixture.Handler.Calls);
    }

    [Fact]
    public async Task InvalidTickerDetailsIdentifyTheirOperationWithoutResponseContent()
    {
        using var fixture = new Fixture("""{"name":"synthetic-key"}""");
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create())
        {
            SelectedTicker = new Ticker("MSFT", "Microsoft")
        };

        await viewModel.DetailCommand.ExecuteAsync();

        Assert.Contains("Ticker details failed: Marketstack returned an invalid response (ticker details).", viewModel.Status);
        Assert.DoesNotContain("synthetic-key", viewModel.Status);
        Assert.Equal(1, fixture.Handler.Calls);
        var previousStatus = viewModel.Status;
        settings.UseSampleData = true;
        Assert.Equal(previousStatus, viewModel.Status);
        Assert.Equal(1, fixture.Handler.Calls);
    }

    [Fact]
    public async Task SearchProviderErrorIsNotReportedAsInvalidResponse()
    {
        using var fixture = new Fixture("""{"error":{"code":101,"type":"invalid_access_key"}}""");
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create()) { Query = "MSFT" };

        await viewModel.SearchCommand.ExecuteAsync();

        Assert.StartsWith("Search failed: Marketstack rejected the API key.", viewModel.Status);
        Assert.DoesNotContain("invalid response", viewModel.Status);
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
        var clock = new TestClock { Now = DateTimeOffset.UtcNow };
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory, clock);
        await service.SearchAsync(false, "abc", 0, false, default);
        clock.Now = clock.Now.AddHours(24);
        Assert.False((await service.SearchAsync(false, "abc", 0, false, default)).IsStale);
        clock.Now = clock.Now.AddTicks(1);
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
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create());
        await viewModel.SearchCommand.ExecuteAsync();
        viewModel.SelectedTicker = Assert.Single(viewModel.Results);
        await viewModel.DetailCommand.ExecuteAsync();
        await viewModel.HistoryCommand.ExecuteAsync();
        Assert.Equal("DEMO", viewModel.Detail!.Symbol);
        Assert.NotEmpty(viewModel.History);
        Assert.Contains("Synthetic sample", viewModel.HistoryStatus);
        Assert.Equal(0, fixture.Handler.Calls);
        Assert.Equal(0, await fixture.Budget.GetUsedAsync());
        Assert.Contains("0/100 requests", viewModel.BudgetStatus);
    }

    [Fact]
    public async Task SampleSearchForMsftExplainsTheLimitedCatalogWithoutUsingLiveClient()
    {
        using var fixture = new Fixture();
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create())
        {
            Query = "MSFT"
        };

        await viewModel.SearchCommand.ExecuteAsync();
        Assert.Empty(viewModel.Results);
        Assert.Equal("No matching tickers.", viewModel.Status);
        Assert.Contains("DEMO and EXAMPLE", viewModel.ModeStatus);
        Assert.Contains("Sample mode only contains DEMO and EXAMPLE", viewModel.SearchStatus);
        Assert.Contains("Settings", viewModel.SearchStatus);
        Assert.Equal(0, fixture.Handler.Calls);

        await viewModel.SearchCommand.ExecuteAsync();
        Assert.Contains("Sample mode only contains DEMO and EXAMPLE", viewModel.SearchStatus);
        Assert.Equal(0, fixture.Handler.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LiveModeUsesMockedMarketstackSearchAndReportsItsResults(bool hasMatch)
    {
        var response = hasMatch
            ? """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"MSFT","name":"Microsoft","stock_exchange":{"mic":"XNAS"}}]}"""
            : """{"pagination":{"offset":0,"count":0,"total":0},"data":[]}""";
        using var fixture = new Fixture(response);
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create())
        {
            Query = "MSFT"
        };

        await viewModel.SearchCommand.ExecuteAsync();

        Assert.Equal(1, fixture.Handler.Calls);
        Assert.Contains("/v2/tickerslist?search=MSFT&limit=100&offset=0", fixture.Handler.Paths[0]);
        Assert.Contains("Marketstack", viewModel.ModeStatus);
        Assert.DoesNotContain("Sample mode only", viewModel.SearchStatus);
        if (hasMatch)
        {
            Assert.Equal("MSFT", Assert.Single(viewModel.Results).Symbol);
            Assert.Equal("XNAS", viewModel.Results[0].Exchange);
            Assert.Equal("Search complete.", viewModel.Status);
        }
        else
        {
            Assert.Empty(viewModel.Results);
            Assert.Equal("No matching tickers.", viewModel.Status);
            Assert.Contains("Results may be cached", viewModel.SearchStatus);
        }
    }

    [Fact]
    public async Task SearchAndSelectionDoNotAutomaticallyRequestDetailsOrHistory()
    {
        using var fixture = new Fixture("""{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"MSFT","name":"Microsoft","stock_exchange":{"mic":"XNAS"}}]}""");
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings())) { UseSampleData = false };
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create()) { Query = "MSFT" };

        await viewModel.SearchCommand.ExecuteAsync();
        viewModel.SelectedTicker = Assert.Single(viewModel.Results);

        Assert.Equal("Search complete.", viewModel.Status);
        Assert.Null(viewModel.Detail);
        Assert.Empty(viewModel.History);
        Assert.Equal(1, fixture.Handler.Calls);
    }

    [Fact]
    public async Task SampleAndLiveSearchCachesAreSeparateAndFailuresAreNotCached()
    {
        using var fixture = new Fixture(
            """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"name":"Microsoft"}]}""",
            """{"pagination":{"offset":0,"count":1,"total":1},"data":[{"ticker":"MSFT","name":"Microsoft"}]}""");
        var service = new MarketDataService(fixture.Client, new SampleMarketDataClient(), fixture.CacheDirectory);
        var settings = new SettingsPageViewModel(new TestSettingsStore(new AppSettings()));
        var viewModel = new TickerSearchPageViewModel(service, settings, fixture.Budget, TestTaskRunner.Create()) { Query = "MSFT" };

        await viewModel.SearchCommand.ExecuteAsync();
        Assert.Empty(viewModel.Results);
        Assert.Equal(0, fixture.Handler.Calls);
        settings.UseSampleData = false;
        Assert.Equal("No matching tickers.", viewModel.Status);

        await viewModel.SearchCommand.ExecuteAsync();
        Assert.Contains("Search failed: Marketstack returned an invalid response (ticker symbol).", viewModel.Status);
        Assert.Equal(1, fixture.Handler.Calls);

        await viewModel.SearchCommand.ExecuteAsync();
        Assert.Equal("MSFT", Assert.Single(viewModel.Results).Symbol);
        Assert.Equal("Search complete.", viewModel.Status);
        Assert.Equal(2, fixture.Handler.Calls);
        await viewModel.SearchCommand.ExecuteAsync();
        Assert.Equal(2, fixture.Handler.Calls);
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

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestPicker : ISaveCsvPicker { public string? PickPath() => null; }
    private sealed class NoopAlerts : IAlertEvaluator
    {
        public Task EvaluateAsync(bool useSampleData, string symbol, string? exchange, MarketSnapshot<MarketPage<EodBar>> snapshot, CancellationToken token) =>
            Task.CompletedTask;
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
