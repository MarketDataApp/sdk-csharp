using System.Globalization;
using System.Text;
using System.Text.Json;
using MarketDataApp.Exceptions;

namespace MarketDataApp;

internal static class JsonResponseParser
{
    private const string DateOnlyFormat = "yyyy-MM-dd";

    public static JsonElement Parse(InternalApiResponse response)
    {
        try
        {
            using var document = JsonDocument.Parse(response.Body);
            return document.RootElement.Clone();
        }
        catch (Exception exception) when (IsParseFailure(exception))
        {
            throw new ParseException(
                "The Market Data API returned invalid JSON.",
                ErrorContext.ForResponse(response.RequestId, response.RequestUrl, response.StatusCode, DateTimeOffset.UtcNow),
                exception);
        }
    }

    public static IReadOnlyList<T> ReadParallelArray<T>(
        JsonElement root,
        Func<ParallelArrayRow, T> factory,
        params string[] fields)
    {
        var lengths = new List<int>(fields.Length);
        foreach (var field in fields)
        {
            if (!root.TryGetProperty(field, out var value))
            {
                continue;
            }

            if (value.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException($"Response field '{field}' must be an array.");
            }

            lengths.Add(value.GetArrayLength());
        }

        if (lengths.Distinct().Skip(1).Any())
        {
            throw new JsonException("Parallel response arrays have different lengths.");
        }

        var count = lengths.Count == 0 ? 0 : lengths[0];

        var rows = new List<T>(count);
        for (var index = 0; index < count; index++)
        {
            rows.Add(factory(new ParallelArrayRow(root, index)));
        }

        return rows;
    }

    public readonly struct ParallelArrayRow(JsonElement root, int index)
    {
        public string? String(string name) => Value(name) is { ValueKind: JsonValueKind.String } value
            ? value.GetString()
            : null;

        // Unlike GetDecimal/GetInt64, GetDouble never throws for a JSON number (overflow maps to
        // ±Infinity), so a ValueKind check alone is sufficient — no TryGetDouble fallback is needed.
        public double? Double(string name) =>
            Value(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

        public decimal? Decimal(string name) => Value(name) is { } value && value.ValueKind == JsonValueKind.Number
            && value.TryGetDecimal(out var result) ? result : null;

        public long? Long(string name) => Value(name) is { } value && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var result) ? result : null;

        public bool? Boolean(string name) => Value(name) is { } value && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

        public DateTimeOffset? Timestamp(string name) => ToDateTime(Value(name));

        private JsonElement? Value(string name)
        {
            if (!root.TryGetProperty(name, out var values)
                || values.ValueKind != JsonValueKind.Array
                || index >= values.GetArrayLength())
            {
                return null;
            }

            var value = values[index];
            return value.ValueKind == JsonValueKind.Null ? null : value;
        }
    }

    /// <summary>
    /// Decodes a response timestamp into a US/Eastern <see cref="DateTimeOffset"/>. A date
    /// alone (<c>yyyy-MM-dd</c>) is midnight US/Eastern of that day; any other string is read
    /// with its UTC offset, or as UTC when it has none.
    /// </summary>
    /// <param name="value">A JSON number of Unix seconds or a JSON string; <see langword="null"/> when the field is absent.</param>
    /// <returns>The timestamp in US/Eastern, or <see langword="null"/> when the value is absent, of another JSON kind, or unreadable.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number of Unix seconds is outside the range of <see cref="DateTimeOffset"/>.</exception>
    public static DateTimeOffset? ToDateTime(JsonElement? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Value.ValueKind == JsonValueKind.Number
            && value.Value.TryGetDouble(out var number))
        {
            return ToEastern(DateTimeOffset.UnixEpoch.AddSeconds(number));
        }

        if (value.Value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.Value.GetString()!;
        // Without the length test, every datetime value would pay for a failed date parse.
        if (text.Length == DateOnlyFormat.Length
            && DateOnly.TryParseExact(text, DateOnlyFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return AtEasternMidnight(date);
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var timestamp))
        {
            return ToEastern(timestamp);
        }

        return null;
    }

    /// <summary>Expresses an instant in US/Eastern.</summary>
    /// <param name="timestamp">The instant to convert.</param>
    /// <returns>The same instant, carrying the EST or EDT offset in force at that moment.</returns>
    private static DateTimeOffset ToEastern(DateTimeOffset timestamp) =>
        TimeZoneInfo.ConvertTime(timestamp, EasternTime.Zone);

    /// <summary>Returns the first instant of a calendar day in US/Eastern.</summary>
    /// <param name="date">The US/Eastern calendar day.</param>
    /// <returns>Midnight of <paramref name="date"/>, carrying the EST or EDT offset in force at that moment.</returns>
    private static DateTimeOffset AtEasternMidnight(DateOnly date)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, EasternTime.Zone.GetUtcOffset(midnight));
    }

    public static DateTimeOffset? Timestamp(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) ? ToDateTime(value) : null;

    public static T Decode<T>(
        InternalApiResponse response,
        Func<JsonElement, T> decoder,
        bool requireStatus = true,
        IReadOnlyList<string>? requestedColumns = null)
    {
        return Decode(
            response,
            decoder,
            default!,
            useDefaultForNoData: false,
            requireStatus,
            requestedColumns);
    }

    public static T DecodeOrDefault<T>(
        InternalApiResponse response,
        Func<JsonElement, T> decoder,
        T noDataValue,
        bool requireStatus = true,
        IReadOnlyList<string>? requestedColumns = null) =>
        Decode(
            response,
            decoder,
            noDataValue,
            useDefaultForNoData: true,
            requireStatus,
            requestedColumns);

    private static T Decode<T>(
        InternalApiResponse response,
        Func<JsonElement, T> decoder,
        T noDataValue,
        bool useDefaultForNoData,
        bool requireStatus,
        IReadOnlyList<string>? requestedColumns)
    {
        if (useDefaultForNoData && IsNoDataStatus(response.StatusCode))
        {
            return noDataValue;
        }

        try
        {
            var root = Parse(response);
            var status = ValidateStatus(root, requireStatus);
            if (useDefaultForNoData && status == "no_data")
            {
                return noDataValue;
            }

            ValidateRequestedColumns(root, requestedColumns);
            return decoder(root);
        }
        catch (Exception exception) when (IsParseFailure(exception))
        {
            throw new ParseException(
                "The Market Data API response did not match the expected shape.",
                ErrorContext.ForResponse(response.RequestId, response.RequestUrl, response.StatusCode, DateTimeOffset.UtcNow),
                exception);
        }

    }

    // internal (not private) so the parse-failure classification can be verified directly per
    // exception type; several arms (e.g. FormatException) are unreachable through the JSON decoders.
    internal static bool IsParseFailure(Exception exception) =>
        exception is JsonException
        or InvalidOperationException
        or FormatException
        or OverflowException
        or ArgumentOutOfRangeException;

    private static string? ValidateStatus(JsonElement root, bool requireStatus)
    {
        if (!root.TryGetProperty("s", out var status))
        {
            if (requireStatus)
            {
                throw new JsonException("Missing response status field 's'.");
            }

            return null;
        }

        if (status.ValueKind != JsonValueKind.String
            || status.GetString() is not ("ok" or "no_data"))
        {
            throw new JsonException(
                $"Unexpected response status '{(status.ValueKind == JsonValueKind.String ? status.GetString() : status.ValueKind.ToString())}'.");
        }

        return status.GetString();
    }

    private static void ValidateRequestedColumns(
        JsonElement root,
        IReadOnlyList<string>? requestedColumns)
    {
        if (requestedColumns is null)
        {
            return;
        }

        foreach (var column in requestedColumns)
        {
            if (!root.TryGetProperty(column, out _))
            {
                throw new JsonException($"Requested response column '{column}' is missing.");
            }
        }
    }

    /// <summary>Wraps decoded JSON values and the response metadata in a typed response.</summary>
    /// <typeparam name="TResponse">The typed response to create.</typeparam>
    /// <typeparam name="T">The type of the decoded values.</typeparam>
    /// <param name="response">The HTTP response the values were decoded from.</param>
    /// <param name="values">The decoded values.</param>
    /// <param name="customize">Sets the response's extra properties; <see langword="null"/> for none.</param>
    /// <returns>The typed response; <c>IsNoData</c> is true for a 404, a 204 or a JSON status of <c>no_data</c>.</returns>
    public static TResponse CreateResponse<TResponse, T>(
        InternalApiResponse response,
        T values,
        Func<TResponse, TResponse>? customize = null)
        where TResponse : MarketDataResponse<T>, new() =>
        CreateResponse(response, values, IsNoData(response), customize);

    /// <summary>Wraps a CSV body and the response metadata in a <see cref="CsvResponse"/>.</summary>
    /// <param name="response">The HTTP response.</param>
    /// <returns>The CSV text without a leading byte order mark; empty, with <c>IsNoData</c> true, for a 404, a 204 or a body that holds no data.</returns>
    public static CsvResponse CreateCsvResponse(InternalApiResponse response)
    {
        var text = ResponseBody.ReadText(response.Body);
        var isNoData = IsNoDataStatus(response.StatusCode) || ResponseBody.IsCsvNoData(text);
        return CreateResponse<CsvResponse, string>(
            response,
            isNoData ? string.Empty : text,
            isNoData,
            customize: null);
    }

    /// <summary>Wraps values and the response metadata in a typed response with a given no-data state.</summary>
    /// <typeparam name="TResponse">The typed response to create.</typeparam>
    /// <typeparam name="T">The type of the values.</typeparam>
    /// <param name="response">The HTTP response.</param>
    /// <param name="values">The values.</param>
    /// <param name="isNoData">Whether the response holds no data.</param>
    /// <param name="customize">Sets the response's extra properties; <see langword="null"/> for none.</param>
    /// <returns>The typed response, with one part for the HTTP response and its raw body.</returns>
    private static TResponse CreateResponse<TResponse, T>(
        InternalApiResponse response,
        T values,
        bool isNoData,
        Func<TResponse, TResponse>? customize)
        where TResponse : MarketDataResponse<T>, new()
    {
        var result = new TResponse
        {
            Values = values,
            StatusCode = response.StatusCode,
            RequestUrl = response.RequestUrl,
            RequestId = response.RequestId,
            RateLimit = response.RateLimit,
            RawBodyBytes = response.Body,
            IsNoData = isNoData,
            Parts =
            [
                new MarketDataResponsePart
                {
                    StatusCode = response.StatusCode,
                    RequestUrl = response.RequestUrl,
                    RequestId = response.RequestId,
                    RateLimit = response.RateLimit,
                    RawBody = Encoding.UTF8.GetString(response.Body)
                }
            ]
        };
        return customize is null ? result : customize(result);
    }

    public static TResponse CreateCompositeResponse<TResponse, T>(
        T values,
        Uri logicalRequestUrl,
        int statusCode,
        byte[] body,
        IReadOnlyList<MarketDataResponsePart> parts)
        where TResponse : MarketDataResponse<T>, new() =>
        new()
        {
            Values = values,
            StatusCode = statusCode,
            RequestUrl = logicalRequestUrl,
            RequestId = null,
            RateLimit = null,
            RawBodyBytes = body,
            IsNoData = statusCode == 404,
            Parts = parts
        };

    /// <summary>Tells whether a status alone means that the response holds no data.</summary>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <returns><see langword="true"/> for a 404 and for a 204, which answers a cached-mode request that the API's cache cannot serve.</returns>
    private static bool IsNoDataStatus(int statusCode) => statusCode is 404 or 204;

    /// <summary>Tells whether a JSON response holds no data.</summary>
    /// <param name="response">The HTTP response.</param>
    /// <returns><see langword="true"/> for a 404, a 204 or a JSON object whose <c>s</c> is <c>no_data</c>; <see langword="false"/> for any other body, including one that is not a JSON object.</returns>
    internal static bool IsNoData(InternalApiResponse response)
    {
        if (IsNoDataStatus(response.StatusCode))
        {
            return true;
        }

        try
        {
            using var document = JsonDocument.Parse(response.Body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("s", out var status)
                && status.ValueKind == JsonValueKind.String
                && status.GetString() == "no_data";
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
