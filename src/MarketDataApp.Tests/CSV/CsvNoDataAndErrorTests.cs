using System.Net;
using System.Text;
using MarketDataApp.Exceptions;
using MarketDataApp.Funds;
using MarketDataApp.Stocks;
using MarketDataApp.Tests.TestSupport;

namespace MarketDataApp.Tests.Csv;

/// <summary>
/// Every <c>*CsvAsync</c> method against the API's CSV no-data answers (the 200 placeholder in
/// both shapes, the 404 <c>no_data</c> table) and its 404 error table, each with and without a
/// leading byte order mark: no-data answers give <c>IsNoData</c> and an empty <c>Csv</c>, and an
/// error table throws <see cref="NotFoundException"/>, as the JSON path does for the same failure.
/// </summary>
public sealed class CsvNoDataAndErrorTests
{
    private const string Bom = "\uFEFF";
    private const string ErrorMessage = "No option found. No option was found for this strike and expiration.";
    private const string OptionSymbol = "AAPL250117C00150000";

    private static readonly Dictionary<string, Func<MarketDataClient, MarketDataRequestOptions, Task<CsvResponse>>> CsvMethods = new()
    {
        ["Stocks.GetQuoteCsvAsync"] = (client, options) => client.Stocks.GetQuoteCsvAsync("AAPL", options: options),
        ["Stocks.GetPricesCsvAsync"] = (client, options) => client.Stocks.GetPricesCsvAsync(["AAPL", "MSFT"], options),
        ["Stocks.GetPriceCsvAsync"] = (client, options) => client.Stocks.GetPriceCsvAsync("AAPL", options),
        ["Stocks.GetQuotesCsvAsync"] = (client, options) => client.Stocks.GetQuotesCsvAsync(["AAPL", "MSFT"], options: options),
        ["Stocks.GetCandlesCsvAsync"] = (client, options) => client.Stocks.GetCandlesCsvAsync(StockResolution.Daily, "AAPL", countback: 5, options: options),
        ["Stocks.GetNewsCsvAsync"] = (client, options) => client.Stocks.GetNewsCsvAsync("AAPL", countback: 3, options: options),
        ["Stocks.GetEarningsCsvAsync"] = (client, options) => client.Stocks.GetEarningsCsvAsync("AAPL", report: "2023-Q4", options: options),
        ["Options.GetLookupCsvAsync"] = (client, options) => client.Options.GetLookupCsvAsync("AAPL 7/28/23 $200 Call", options),
        ["Options.GetExpirationsCsvAsync"] = (client, options) => client.Options.GetExpirationsCsvAsync("AAPL", options: options),
        ["Options.GetQuoteCsvAsync"] = (client, options) => client.Options.GetQuoteCsvAsync(OptionSymbol, options: options),
        ["Options.GetQuotesCsvAsync"] = async (client, options) =>
            (await client.Options.GetQuotesCsvAsync([OptionSymbol], options: options))[OptionSymbol],
        ["Options.GetChainCsvAsync"] = (client, options) => client.Options.GetChainCsvAsync("AAPL", options: options),
        ["Funds.GetCandlesCsvAsync"] = (client, options) => client.Funds.GetCandlesCsvAsync(FundResolution.Daily, "SPY", countback: 5, options: options),
        ["Markets.GetStatusCsvAsync"] = (client, options) => client.Markets.GetStatusCsvAsync("US", options: options),
    };

    private static readonly Dictionary<string, (HttpStatusCode Status, string Body, bool HeadersOff)> NoDataBodies = new()
    {
        ["200 placeholder"] = (HttpStatusCode.OK, "0\r\n\"\"\r\n", false),
        ["200 placeholder, headers off"] = (HttpStatusCode.OK, "\"\"\r\n", true),
        ["200 placeholder with BOM"] = (HttpStatusCode.OK, Bom + "0\r\n\"\"\r\n", false),
        ["200 placeholder with BOM, headers off"] = (HttpStatusCode.OK, Bom + "\"\"\r\n", true),
        ["200 JSON no_data"] = (HttpStatusCode.OK, """{"s":"no_data"}""", false),
        ["404 no_data table"] = (HttpStatusCode.NotFound, "s,errmsg\r\nno_data,Symbol not found.\r\n", false),
        ["404 no_data table, headers off"] = (HttpStatusCode.NotFound, "no_data,Symbol not found.\r\n", true),
        ["404 no_data table with BOM"] = (HttpStatusCode.NotFound, Bom + "s,errmsg\r\nno_data,Symbol not found.\r\n", false),
        ["404 empty body"] = (HttpStatusCode.NotFound, string.Empty, false),
    };

    private static readonly Dictionary<string, (string Body, bool HeadersOff)> ErrorBodies = new()
    {
        ["404 error table"] = ($"s,errmsg\r\nerror,{ErrorMessage}\r\n", false),
        ["404 error table, headers off"] = ($"error,{ErrorMessage}\r\n", true),
        ["404 error table with BOM"] = (Bom + $"s,errmsg\r\nerror,{ErrorMessage}\r\n", false),
        ["404 JSON error"] = ($$"""{"s":"error","errmsg":"{{ErrorMessage}}"}""", false),
    };

    /// <summary>Pairs every CSV method with every no-data body.</summary>
    public static TheoryData<string, string> MethodsAndNoDataBodies() => Pairs(NoDataBodies.Keys);

    /// <summary>Pairs every CSV method with every 404 error body.</summary>
    public static TheoryData<string, string> MethodsAndErrorBodies() => Pairs(ErrorBodies.Keys);

    /// <summary>Checks that a no-data answer gives <c>IsNoData</c>, an empty <c>Csv</c>, and an empty <c>.csv</c> file, with the raw body kept.</summary>
    [Theory]
    [MemberData(nameof(MethodsAndNoDataBodies))]
    public async Task NoDataAnswer_IsNoDataWithEmptyCsv(string method, string bodyName)
    {
        var (status, body, headersOff) = NoDataBodies[bodyName];
        var handler = Respond(status, body);
        var client = MarketDataTestClient.Create(handler);

        var response = await CsvMethods[method](client, new MarketDataRequestOptions { Headers = headersOff ? false : null });

        Assert.True(response.IsNoData);
        Assert.Equal(string.Empty, response.Csv);
        Assert.Equal(string.Empty, response.Values);
        Assert.Equal((int)status, response.StatusCode);
        Assert.Equal(body, response.RawBody);
        Assert.Equal(body, Assert.Single(response.Parts).RawBody);
        Assert.Equal(headersOff, handler.LastRequest!.RequestUri!.Query.Contains("headers=false", StringComparison.Ordinal));
        await AssertSavedCsvAsync(response, string.Empty);
    }

    /// <summary>Checks that a 404 error table or JSON error throws <see cref="NotFoundException"/> with the API's message.</summary>
    [Theory]
    [MemberData(nameof(MethodsAndErrorBodies))]
    public async Task NotFoundErrorAnswer_ThrowsNotFoundException(string method, string bodyName)
    {
        var (body, headersOff) = ErrorBodies[bodyName];
        var client = MarketDataTestClient.Create(Respond(HttpStatusCode.NotFound, body));

        var exception = await Assert.ThrowsAsync<NotFoundException>(
            () => CsvMethods[method](client, new MarketDataRequestOptions { Headers = headersOff ? false : null }));

        Assert.Equal(404, exception.StatusCode);
        Assert.Contains(ErrorMessage, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Checks that bodies close to the no-data answer, or with a byte order mark, are still returned as data.</summary>
    [Theory]
    [InlineData("symbol,mid\r\nAAPL,1.5\r\n", "symbol,mid\r\nAAPL,1.5\r\n")]
    [InlineData(Bom + "symbol,mid\r\nAAPL,1.5\r\n", "symbol,mid\r\nAAPL,1.5\r\n")]
    [InlineData("symbol,mid\r\nAA" + Bom + "PL,1.5\r\n", "symbol,mid\r\nAA" + Bom + "PL,1.5\r\n")]
    [InlineData("symbol,mid\r\n", "symbol,mid\r\n")]
    [InlineData("150.25\r\n", "150.25\r\n")]
    [InlineData("\"AAPL\"\r\n", "\"AAPL\"\r\n")]
    [InlineData("0\r\n1\r\n", "0\r\n1\r\n")]
    [InlineData("error,1.5\r\n", "error,1.5\r\n")]
    [InlineData("no_data,1.5\r\n", "no_data,1.5\r\n")]
    public async Task DataAnswer_IsReturnedWithoutALeadingByteOrderMark(string body, string expectedCsv)
    {
        var client = MarketDataTestClient.Create(Respond(HttpStatusCode.OK, body));

        var response = await client.Stocks.GetPricesCsvAsync(["AAPL"]);

        Assert.False(response.IsNoData);
        Assert.Equal(expectedCsv, response.Csv);
        Assert.Equal(body, response.RawBody);
        await AssertSavedCsvAsync(response, expectedCsv);
    }

    /// <summary>Checks that a CSV error table on a 400 still throws <see cref="BadRequestException"/>.</summary>
    [Fact]
    public async Task BadRequestErrorTable_StillThrowsBadRequestException()
    {
        var client = MarketDataTestClient.Create(
            Respond(HttpStatusCode.BadRequest, "s,errmsg\r\nerror,Invalid option symbol.\r\n"));

        var exception = await Assert.ThrowsAsync<BadRequestException>(
            () => client.Options.GetQuoteCsvAsync("NOTASYMBOL"));

        Assert.Equal(400, exception.StatusCode);
    }

    /// <summary>Checks that one symbol's 404 error table fails the whole multi-symbol options call, and that it is not retried.</summary>
    [Fact]
    public async Task OptionsQuotesCsv_OneSymbolErrorTable_FailsTheWholeCall()
    {
        var requests = 0;
        var client = MarketDataTestClient.Create(new StubHttpMessageHandler(request =>
        {
            Interlocked.Increment(ref requests);
            return request.RequestUri!.AbsolutePath.Contains("BAD", StringComparison.Ordinal)
                ? Response(HttpStatusCode.NotFound, $"s,errmsg\r\nerror,{ErrorMessage}\r\n")
                : Response(HttpStatusCode.OK, $"optionSymbol,bid\r\n{OptionSymbol},1.5\r\n");
        }));

        await Assert.ThrowsAsync<NotFoundException>(
            () => client.Options.GetQuotesCsvAsync([OptionSymbol, "BAD"]));
        Assert.Equal(2, requests);
    }

    /// <summary>Builds the theory rows of every CSV method crossed with the given body names.</summary>
    /// <param name="bodyNames">The body names.</param>
    /// <returns>One row per method and body.</returns>
    private static TheoryData<string, string> Pairs(IEnumerable<string> bodyNames)
    {
        var data = new TheoryData<string, string>();
        foreach (var method in CsvMethods.Keys)
        {
            foreach (var bodyName in bodyNames)
            {
                data.Add(method, bodyName);
            }
        }

        return data;
    }

    /// <summary>Writes the response to a <c>.csv</c> file and checks the file's text.</summary>
    /// <param name="response">The CSV response.</param>
    /// <param name="expected">The text the file must hold.</param>
    private static async Task AssertSavedCsvAsync(CsvResponse response, string expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mdapp-{Guid.NewGuid():N}.csv");
        try
        {
            await response.SaveToFileAsync(path);
            Assert.Equal(Encoding.UTF8.GetBytes(expected), await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Creates a handler that answers every request with one status and body.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="body">The body text, encoded as UTF-8 without an added byte order mark.</param>
    /// <returns>The handler.</returns>
    private static StubHttpMessageHandler Respond(HttpStatusCode status, string body) =>
        new(_ => Response(status, body));

    /// <summary>Creates an HTTP response with a UTF-8 body.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="body">The body text, encoded as UTF-8 without an added byte order mark.</param>
    /// <returns>The response.</returns>
    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
}
