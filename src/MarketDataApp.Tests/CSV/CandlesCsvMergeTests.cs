using System.Net;
using System.Text;
using MarketDataApp.Exceptions;
using MarketDataApp.Stocks;
using MarketDataApp.Tests.TestSupport;

namespace MarketDataApp.Tests.Csv;

/// <summary>
/// The chunked <c>GetCandlesCsvAsync</c> merge over three one-year chunks, each answered by its
/// <c>from=</c> date so the parallel requests stay deterministic: parts with no data add no rows
/// and never become the header, an error part fails the call, each later header is compared to
/// the first, and a leading byte order mark never reaches the merged text.
/// </summary>
public sealed class CandlesCsvMergeTests
{
    private const string Bom = "\uFEFF";
    private const string Placeholder = "0\r\n\"\"\r\n";
    private const string HeaderlessPlaceholder = "\"\"\r\n";

    private static readonly string[] ChunkStarts = ["from=2020-01-01", "from=2021-01-01", "from=2022-01-02"];

    private static readonly string[] Rows = ["1,101\r\n", "2,102\r\n", "3,103\r\n"];

    private static readonly Dictionary<string, (HttpStatusCode Status, string Body)> NoDataParts = new()
    {
        ["200 placeholder"] = (HttpStatusCode.OK, Placeholder),
        ["200 placeholder with BOM"] = (HttpStatusCode.OK, Bom + Placeholder),
        ["200 empty body"] = (HttpStatusCode.OK, string.Empty),
        ["404 no_data table"] = (HttpStatusCode.NotFound, "s,errmsg\r\nno_data,Symbol not found.\r\n"),
    };

    private static readonly Dictionary<string, (HttpStatusCode Status, string Body)> HeaderlessNoDataParts = new()
    {
        ["200 placeholder"] = (HttpStatusCode.OK, HeaderlessPlaceholder),
        ["200 placeholder with BOM"] = (HttpStatusCode.OK, Bom + HeaderlessPlaceholder),
        ["404 no_data table"] = (HttpStatusCode.NotFound, "no_data,Symbol not found.\r\n"),
    };

    /// <summary>Pairs every chunk position with every no-data part, headers on.</summary>
    public static TheoryData<int, string> PositionsAndNoDataParts() => Pairs(NoDataParts.Keys);

    /// <summary>Pairs every chunk position with every no-data part, headers off.</summary>
    public static TheoryData<int, string> PositionsAndHeaderlessNoDataParts() => Pairs(HeaderlessNoDataParts.Keys);

    /// <summary>Lists every chunk position.</summary>
    public static TheoryData<int> Positions() => new() { 0, 1, 2 };

    /// <summary>Checks that a no-data part first, in the middle, or last adds no rows and leaves the real header first.</summary>
    [Theory]
    [MemberData(nameof(PositionsAndNoDataParts))]
    public async Task NoDataPart_AddsNoRows_HeadersOn(int position, string partName)
    {
        var parts = DataParts(headers: true);
        parts[position] = NoDataParts[partName];
        var client = MarketDataTestClient.Create(Chunks(parts));

        var response = await client.Stocks.GetCandlesCsvAsync(ThreeChunks());

        Assert.Equal("t,c\r\n" + string.Concat(Rows.Where((_, index) => index != position)), response.Csv);
        Assert.False(response.IsNoData);
        Assert.Equal(200, response.StatusCode);
        Assert.Equal(3, response.Parts.Count);
    }

    /// <summary>Checks that a no-data part first, in the middle, or last adds no rows with headers off.</summary>
    [Theory]
    [MemberData(nameof(PositionsAndHeaderlessNoDataParts))]
    public async Task NoDataPart_AddsNoRows_HeadersOff(int position, string partName)
    {
        var parts = DataParts(headers: false);
        parts[position] = HeaderlessNoDataParts[partName];
        var client = MarketDataTestClient.Create(Chunks(parts));

        var response = await client.Stocks.GetCandlesCsvAsync(
            ThreeChunks(), new MarketDataRequestOptions { Headers = false });

        Assert.Equal(string.Concat(Rows.Where((_, index) => index != position)), response.Csv);
        Assert.False(response.IsNoData);
        Assert.Equal(200, response.StatusCode);
    }

    /// <summary>Checks that a 404 error part first, in the middle, or last fails the call with <see cref="NotFoundException"/>.</summary>
    [Theory]
    [MemberData(nameof(Positions))]
    public async Task ErrorPart_ThrowsNotFoundException(int position)
    {
        var parts = DataParts(headers: true);
        parts[position] = (HttpStatusCode.NotFound, "s,errmsg\r\nerror,No candles found.\r\n");
        var client = MarketDataTestClient.Create(Chunks(parts));

        var exception = await Assert.ThrowsAsync<NotFoundException>(
            () => client.Stocks.GetCandlesCsvAsync(ThreeChunks()));

        Assert.Contains("No candles found.", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Checks that a call whose parts are all no-data answers is no data, with an empty CSV and file.</summary>
    [Theory]
    [InlineData(Placeholder, null)]
    [InlineData(HeaderlessPlaceholder, false)]
    public async Task AllPartsPlaceholders_IsNoData(string placeholder, bool? headers)
    {
        var client = MarketDataTestClient.Create(Chunks(
            (HttpStatusCode.OK, placeholder), (HttpStatusCode.OK, Bom + placeholder), (HttpStatusCode.OK, placeholder)));

        var response = await client.Stocks.GetCandlesCsvAsync(
            ThreeChunks(), new MarketDataRequestOptions { Headers = headers });

        Assert.True(response.IsNoData);
        Assert.Equal(404, response.StatusCode);
        Assert.Equal(string.Empty, response.Csv);
        Assert.Equal(string.Empty, response.RawBody);
        Assert.Equal(3, response.Parts.Count);
        Assert.All(response.Parts, part => Assert.Contains("\"\"", part.RawBody, StringComparison.Ordinal));
    }

    /// <summary>Checks that a byte order mark on the first or a later part never reaches the merged CSV, headers on and off.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(2, false)]
    public async Task ByteOrderMark_IsRemovedFromEachPart(int position, bool headers)
    {
        var parts = DataParts(headers);
        parts[position] = (parts[position].Status, Bom + parts[position].Body);
        var client = MarketDataTestClient.Create(Chunks(parts));

        var response = await client.Stocks.GetCandlesCsvAsync(
            ThreeChunks(), new MarketDataRequestOptions { Headers = headers ? null : false });

        Assert.Equal((headers ? "t,c\r\n" : string.Empty) + string.Concat(Rows), response.Csv);
        Assert.DoesNotContain(Bom, response.Csv, StringComparison.Ordinal);
    }

    /// <summary>Checks that a later part whose header row differs from the first fails the call with <see cref="ParseException"/>.</summary>
    [Fact]
    public async Task DifferentHeaderRow_ThrowsParseException()
    {
        var parts = DataParts(headers: true);
        parts[1] = (HttpStatusCode.OK, "t,o\r\n2,5\r\n");
        var client = MarketDataTestClient.Create(Chunks(parts));

        var exception = await Assert.ThrowsAsync<ParseException>(
            () => client.Stocks.GetCandlesCsvAsync(ThreeChunks()));

        Assert.Contains("different header rows", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Checks that header-only parts, with or without a line break, add a header but no rows.</summary>
    [Fact]
    public async Task HeaderOnlyParts_AddNoRows()
    {
        var client = MarketDataTestClient.Create(Chunks(
            (HttpStatusCode.OK, "t,c"), (HttpStatusCode.OK, "t,c\r\n2,102\r\n"), (HttpStatusCode.OK, "t,c")));

        var response = await client.Stocks.GetCandlesCsvAsync(ThreeChunks());

        Assert.Equal("t,c" + Environment.NewLine + "2,102\r\n", response.Csv);
        Assert.False(response.IsNoData);
    }

    /// <summary>Builds the theory rows of every chunk position crossed with the given part names.</summary>
    /// <param name="partNames">The part names.</param>
    /// <returns>One row per position and part.</returns>
    private static TheoryData<int, string> Pairs(IEnumerable<string> partNames)
    {
        var data = new TheoryData<int, string>();
        foreach (var position in new[] { 0, 1, 2 })
        {
            foreach (var partName in partNames)
            {
                data.Add(position, partName);
            }
        }

        return data;
    }

    /// <summary>Returns three data parts, one row each.</summary>
    /// <param name="headers">Whether each part starts with the <c>t,c</c> header row.</param>
    /// <returns>The parts, in chunk order.</returns>
    private static (HttpStatusCode Status, string Body)[] DataParts(bool headers) =>
        Rows.Select(row => (HttpStatusCode.OK, (headers ? "t,c\r\n" : string.Empty) + row)).ToArray();

    /// <summary>Returns a five-minute candles request that the SDK splits into the three chunks of <see cref="ChunkStarts"/>.</summary>
    /// <returns>The request.</returns>
    private static StockCandlesRequest ThreeChunks() =>
        new(StockResolution.Minutes(5), "AAPL") { From = new DateOnly(2020, 1, 1), To = new DateOnly(2022, 6, 1) };

    /// <summary>Creates a handler that answers each chunk by its <c>from=</c> date.</summary>
    /// <param name="parts">The status and body of each chunk, in chunk order.</param>
    /// <returns>The handler.</returns>
    private static StubHttpMessageHandler Chunks(params (HttpStatusCode Status, string Body)[] parts) =>
        new(request =>
        {
            var index = Array.FindIndex(
                ChunkStarts, start => request.RequestUri!.Query.Contains(start, StringComparison.Ordinal));
            var (status, body) = parts[index];
            return new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };
        });
}
