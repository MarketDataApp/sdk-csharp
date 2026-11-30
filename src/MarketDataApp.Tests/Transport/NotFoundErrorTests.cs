using System.Net;
using System.Text;
using MarketDataApp.Exceptions;
using MarketDataApp.Stocks;
using MarketDataApp.Tests.TestSupport;

namespace MarketDataApp.Tests.Transport;

/// <summary>
/// The JSON path for a 404: a body with <c>s</c> = <c>error</c> throws
/// <see cref="NotFoundException"/> once, without a retry, and every other 404 stays the
/// no-data answer.
/// </summary>
public sealed class NotFoundErrorTests
{
    private const string ErrorMessage = "No option found. No option was found for this strike and expiration.";
    private const string OptionSymbol = "AAPL250117C00150000";

    /// <summary>Checks that a JSON 404 error, with or without a leading byte order mark, throws <see cref="NotFoundException"/> after one request.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")]
    public async Task JsonErrorOn404_ThrowsNotFoundExceptionWithoutRetry(string prefix)
    {
        var requests = 0;
        var client = MarketDataTestClient.Create(new StubHttpMessageHandler(_ =>
        {
            Interlocked.Increment(ref requests);
            return Response(HttpStatusCode.NotFound, prefix + $$"""{"s":"error","errmsg":"{{ErrorMessage}}"}""");
        }));

        var exception = await Assert.ThrowsAsync<NotFoundException>(
            () => client.Options.GetQuoteAsync(OptionSymbol));

        Assert.Equal(404, exception.StatusCode);
        Assert.Contains(ErrorMessage, exception.Message, StringComparison.Ordinal);
        Assert.Equal(1, requests);
    }

    /// <summary>Checks that a 404 that is not an error envelope stays the no-data answer.</summary>
    [Theory]
    [InlineData("""{"s":"no_data","errmsg":"Symbol not found."}""")]
    [InlineData("""{"s":"no_data"}""")]
    [InlineData("<html>Not Found</html>")]
    [InlineData("")]
    public async Task NoDataOn404_IsNoData(string body)
    {
        var client = MarketDataTestClient.Create(new StubHttpMessageHandler(_ => Response(HttpStatusCode.NotFound, body)));

        var response = await client.Stocks.GetQuotesAsync(new StockQuotesRequest("ZZZZZZ"));

        Assert.True(response.IsNoData);
        Assert.Empty(response.Values);
        Assert.Equal(404, response.StatusCode);
    }

    /// <summary>Checks that one symbol's 404 error fails the whole multi-symbol JSON options call.</summary>
    [Fact]
    public async Task OptionsQuotes_OneSymbolError_FailsTheWholeCall()
    {
        var client = MarketDataTestClient.Create(new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.Contains("BAD", StringComparison.Ordinal)
                ? Response(HttpStatusCode.NotFound, $$"""{"s":"error","errmsg":"{{ErrorMessage}}"}""")
                : Response(HttpStatusCode.OK, """{"s":"ok","optionSymbol":["AAPL250117C00150000"]}""")));

        await Assert.ThrowsAsync<NotFoundException>(
            () => client.Options.GetQuotesAsync([OptionSymbol, "BAD"]));
    }

    /// <summary>Creates an HTTP response with a UTF-8 body.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="body">The body text, encoded as UTF-8 without an added byte order mark.</param>
    /// <returns>The response.</returns>
    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
}
