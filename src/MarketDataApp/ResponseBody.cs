using System.Text;
using System.Text.Json;

namespace MarketDataApp;

/// <summary>Reads the text, the status envelope, and the CSV no-data answer of an API response body.</summary>
internal static class ResponseBody
{
    private const char ByteOrderMark = '\uFEFF';

    /// <summary>Decodes a response body as UTF-8 text and removes a leading byte order mark.</summary>
    /// <param name="body">The raw response body.</param>
    /// <returns>The body text without a leading U+FEFF; a mark inside the text is kept.</returns>
    public static string ReadText(byte[] body)
    {
        var text = Encoding.UTF8.GetString(body);
        return text.StartsWith(ByteOrderMark) ? text[1..] : text;
    }

    /// <summary>Tells whether a body is the API's error answer: a JSON object or a CSV <c>s,errmsg</c> table whose status is <c>error</c>.</summary>
    /// <param name="text">The body text, without a leading byte order mark.</param>
    /// <returns><see langword="true"/> when the JSON <c>s</c> field, or the first field of the CSV table's single row (with or without its header row), is <c>error</c>.</returns>
    public static bool IsError(string text) =>
        ReadJsonStatus(text) == "error" || IsCsvErrorTable(text);

    /// <summary>Tells whether a CSV body holds no data: an empty body, the API's empty answer (<c>0</c> over <c>""</c>, or <c>""</c> alone with headers off), or a JSON object whose status is <c>no_data</c>.</summary>
    /// <param name="text">The body text, without a leading byte order mark.</param>
    /// <returns><see langword="true"/> when the body carries no rows of data.</returns>
    public static bool IsCsvNoData(string text) =>
        text.AsSpan().TrimEnd("\r\n") is "" or "\"\"" or "0\n\"\"" or "0\r\n\"\""
        || ReadJsonStatus(text) == "no_data";

    /// <summary>Reads the <c>s</c> field of a JSON object body.</summary>
    /// <param name="text">The body text, without a leading byte order mark.</param>
    /// <returns>The string value of <c>s</c>, or <see langword="null"/> when the text is not a JSON object or has no string <c>s</c>.</returns>
    private static string? ReadJsonStatus(string text)
    {
        if (!text.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.TryGetProperty("s", out var status)
                && status.ValueKind == JsonValueKind.String
                    ? status.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Tells whether a body is the CSV error table: one <c>error</c> row, under an <c>s,errmsg</c> header row or alone.</summary>
    /// <param name="text">The body text, without a leading byte order mark.</param>
    /// <returns><see langword="true"/> when the table's single row starts with the field <c>error</c>.</returns>
    private static bool IsCsvErrorTable(string text)
    {
        var row = text.AsSpan().TrimEnd("\r\n");
        var newline = row.IndexOf('\n');
        if (newline >= 0)
        {
            if (!row[..newline].TrimEnd('\r').SequenceEqual("s,errmsg"))
            {
                return false;
            }

            row = row[(newline + 1)..];
            if (row.Contains('\n'))
            {
                return false;
            }
        }

        var comma = row.IndexOf(',');
        return (comma < 0 ? row : row[..comma]).SequenceEqual("error");
    }
}
