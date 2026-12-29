using System.Text;
using MarketDataApp;

namespace MarketDataApp.Tests.Parsing;

/// <summary>
/// Direct tests for <c>ResponseBody</c> and the JSON no-data reading: the leading byte order
/// mark and the CSV no-data answer, including bodies that look close to it but are data.
/// </summary>
public sealed class ResponseBodyTests
{
    /// <summary>Checks that only a leading byte order mark is removed from the decoded body.</summary>
    [Theory]
    [InlineData("t,c\r\n1,2\r\n", "t,c\r\n1,2\r\n")]
    [InlineData("\uFEFFt,c\r\n1,2\r\n", "t,c\r\n1,2\r\n")]
    [InlineData("t,c\r\n\uFEFF1,2\r\n", "t,c\r\n\uFEFF1,2\r\n")]
    [InlineData("\uFEFF", "")]
    [InlineData("", "")]
    public void ReadText_RemovesOnlyALeadingByteOrderMark(string body, string expected)
    {
        Assert.Equal(expected, ResponseBody.ReadText(Encoding.UTF8.GetBytes(body)));
    }

    /// <summary>Checks which CSV bodies count as the no-data answer.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("\r\n", true)]
    [InlineData("\"\"", true)]
    [InlineData("\"\"\r\n", true)]
    [InlineData("0\r\n\"\"\r\n", true)]
    [InlineData("0\r\n\"\"", true)]
    [InlineData("0\n\"\"\n", true)]
    [InlineData("""{"s":"no_data"}""", true)]
    [InlineData("""{"s":"ok"}""", false)]
    [InlineData("""{"s":1}""", false)]
    [InlineData("""{"a":1}""", false)]
    [InlineData("{not json", false)]
    [InlineData("0\r\n1\r\n", false)]
    [InlineData("0\r\n", false)]
    [InlineData("\"x\"\r\n", false)]
    [InlineData("150.25\r\n", false)]
    [InlineData("t,c\r\n", false)]
    [InlineData("t,c\r\n1,2\r\n", false)]
    [InlineData("no_data,1.5\r\n", false)]
    public void IsCsvNoData_MatchesOnlyTheEmptyAnswer(string text, bool expected)
    {
        Assert.Equal(expected, ResponseBody.IsCsvNoData(text));
    }

    /// <summary>Checks that the JSON no-data reading never throws for a body that is not a JSON object.</summary>
    [Theory]
    [InlineData(200, """{"s":"no_data"}""", true)]
    [InlineData(200, """{"s":"ok"}""", false)]
    [InlineData(200, "\"\"\r\n", false)]
    [InlineData(200, "[1]", false)]
    [InlineData(200, "0\r\n\"\"\r\n", false)]
    [InlineData(404, "", true)]
    [InlineData(204, "", true)]
    public void JsonIsNoData_ReadsOnlyAJsonObjectStatus(int statusCode, string body, bool expected)
    {
        var response = new InternalApiResponse(
            Encoding.UTF8.GetBytes(body), new Uri("https://api.marketdata.app/v1/test/"), statusCode, null, null);

        Assert.Equal(expected, JsonResponseParser.IsNoData(response));
    }
}
