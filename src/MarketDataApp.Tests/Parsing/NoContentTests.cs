using System.Collections;
using System.Net;
using MarketDataApp;
using MarketDataApp.Exceptions;
using MarketDataApp.Tests.TestSupport;

namespace MarketDataApp.Tests.Parsing;

/// <summary>
/// Tests for the empty 204 that the API sends when its cache cannot serve a request in cached
/// mode: it is no data, as a 404 is, and keeps its own status.
/// </summary>
public sealed class NoContentTests
{
    private const string Hit = "AAPL271217C00255000";
    private const string Miss = "AAPL271217P00255000";

    private static readonly MarketDataRequestOptions Cached = new() { Mode = Mode.Cached };

    private static readonly Dictionary<string, Func<MarketDataClient, Task<Answer>>> Methods = new()
    {
        ["Stocks.GetQuoteAsync"] = async client => Read(await client.Stocks.GetQuoteAsync("AAPL", options: Cached)),
        ["Stocks.GetQuotesAsync"] = async client => Read(await client.Stocks.GetQuotesAsync(["AAPL"], options: Cached)),
        ["Stocks.GetPriceAsync"] = async client => Read(await client.Stocks.GetPriceAsync("AAPL", options: Cached)),
        ["Stocks.GetPricesAsync"] = async client => Read(await client.Stocks.GetPricesAsync(["AAPL"], options: Cached)),
        ["Options.GetChainAsync"] = async client => Read(await client.Options.GetChainAsync("AAPL", options: Cached)),
        ["Options.GetQuoteAsync"] = async client => Read(await client.Options.GetQuoteAsync(Miss, options: Cached)),
        ["Options.GetExpirationsAsync"] = async client => Read(await client.Options.GetExpirationsAsync("AAPL", options: Cached)),
        ["Options.GetLookupAsync"] = async client => Read(await client.Options.GetLookupAsync("AAPL 12/17/27 $255 C", options: Cached)),
    };

    /// <summary>The parts of a typed response that the tests check.</summary>
    private sealed record Answer(bool IsNoData, int StatusCode, string RawBody, IEnumerable? Values);

    /// <summary>Reads the parts under test from a typed response.</summary>
    /// <typeparam name="T">The type of the decoded values.</typeparam>
    /// <param name="response">The response.</param>
    /// <returns>Its no-data state, status, raw body and values.</returns>
    private static Answer Read<T>(MarketDataResponse<T> response) =>
        new(response.IsNoData, response.StatusCode, response.RawBody, response.Values as IEnumerable);

    /// <summary>Lists the methods under test.</summary>
    /// <returns>One row per method name.</returns>
    public static TheoryData<string> MethodNames() => [.. Methods.Keys];

    /// <summary>Checks that a 204 gives <c>IsNoData</c>, empty <c>Values</c> and the status 204.</summary>
    [Theory]
    [MemberData(nameof(MethodNames))]
    public async Task NoContent_IsNoDataWithItsOwnStatus(string method)
    {
        var client = MarketDataTestClient.Create(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent)));

        var response = await Methods[method](client);

        Assert.True(response.IsNoData);
        Assert.Equal(204, response.StatusCode);
        Assert.Equal(string.Empty, response.RawBody);
        Assert.Empty(Assert.IsAssignableFrom<IEnumerable>(response.Values));
    }

    /// <summary>Checks that one contract missing from the cache leaves the other contracts as data.</summary>
    [Fact]
    public async Task GetQuotesAsync_OneNoContent_KeepsTheOtherContracts()
    {
        var client = MarketDataTestClient.Create(new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.Contains(Miss, StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : new HttpResponseMessage(HttpStatusCode.NonAuthoritativeInformation)
                {
                    Content = new StringContent($$"""{"s":"ok","optionSymbol":["{{Hit}}"],"last":[64.97]}""")
                }));

        var responses = await client.Options.GetQuotesAsync([Hit, Miss], options: Cached);

        Assert.False(responses[Hit].IsNoData);
        Assert.Equal(203, responses[Hit].StatusCode);
        Assert.Equal(64.97m, Assert.Single(responses[Hit].Values).Last);
        Assert.True(responses[Miss].IsNoData);
        Assert.Equal(204, responses[Miss].StatusCode);
        Assert.Empty(responses[Miss].Values);
    }

    /// <summary>Checks that a 204 to the user endpoint, which has no empty form, is still a parse error.</summary>
    [Fact]
    public async Task GetUserAsync_NoContent_ThrowsParseException()
    {
        var client = MarketDataTestClient.Create(
            new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent)));

        await Assert.ThrowsAsync<ParseException>(() => client.Utilities.GetUserAsync());
    }
}
