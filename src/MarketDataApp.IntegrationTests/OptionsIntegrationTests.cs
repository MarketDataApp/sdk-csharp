using MarketDataApp.Exceptions;
using MarketDataApp.Options;

namespace MarketDataApp.IntegrationTests;

public sealed class OptionsIntegrationTests : IntegrationTestBase
{
    /// <summary>
    /// Verifies that live expirations are returned and that each one is midnight US/Eastern of
    /// its day, carrying the EST or EDT offset in force on that date.
    /// </summary>
    [IntegrationFact]
    public async Task Expirations_ReturnExpectedShape()
    {
        var response = await Client.Options.GetExpirationsAsync(
            new OptionsExpirationsRequest("AAPL"));
        var eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

        AssertSuccess(response.StatusCode);
        Assert.NotEmpty(response.Values);
        Assert.All(response.Values, expiration =>
        {
            Assert.Equal(TimeSpan.Zero, expiration.TimeOfDay);
            Assert.Equal(eastern.GetUtcOffset(expiration.DateTime), expiration.Offset);
        });
    }

    [IntegrationFact]
    public async Task Chain_ReturnsExpectedShape()
    {
        var response = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL")
            {
                Side = OptionSide.Call,
                StrikeLimit = 2
            });

        AssertSuccess(response.StatusCode);
        Assert.NotEmpty(response.Values);
    }

    [IntegrationFact]
    public async Task Quote_ReturnsExpectedShape()
    {
        // Resolve a currently-tradeable contract from the chain, then quote it directly.
        var chain = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL")
            {
                Side = OptionSide.Call,
                StrikeLimit = 1
            });
        AssertSuccess(chain.StatusCode);
        var optionSymbol = chain.Values[0].OptionSymbol;
        Assert.False(string.IsNullOrWhiteSpace(optionSymbol));

        var response = await Client.Options.GetQuoteAsync(new OptionsQuoteRequest(optionSymbol!));

        AssertSuccess(response.StatusCode);
        Assert.NotEmpty(response.Values);
    }

    /// <summary>
    /// A single <c>dte</c> value (the form the SDK has always sent as a plain integer)
    /// still limits the chain to contracts sharing one closest expiration.
    /// </summary>
    [IntegrationFact]
    public async Task Chain_DteSingleValue_SelectsOneClosestExpiration()
    {
        var response = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL") { Expiration = ExpirationFilter.ForDte(30) });

        AssertSuccess(response.StatusCode);
        Assert.NotEmpty(response.Values);
        Assert.Single(DistinctExpirations(response.Values));
    }

    /// <summary>
    /// A comma-separated <c>dte</c> list selects, for each listed value, the expiration(s)
    /// among those the underlying actually offers that are closest to it (ties included).
    /// Since AAPL's offered expirations closest to 15, 30, and 45 days are not all the same
    /// one, a single collapsed expiration cannot satisfy this.
    /// </summary>
    /// <remarks>
    /// Compared by calendar date, not by instant: <c>GetExpirationsAsync</c> reports each
    /// expiration at midnight Eastern, while the chain's <see cref="OptionQuote.Expiration"/>
    /// carries the contract's settlement time of day (e.g. 16:00 Eastern for a standard
    /// contract), so the two would never be equal as full timestamps for the same date.
    /// </remarks>
    /// <remarks>
    /// Anchored to a fixed historical date rather than the runner's wall clock: the API
    /// rejects today's date on <see cref="OptionsExpirationsRequest.Date"/> and
    /// <see cref="OptionsChainRequest.Date"/> ("the date parameter is used for historical
    /// queries only"), and computing "today" locally would still race the server's own clock
    /// across the Eastern midnight boundary. A fixed past date passed to both requests below
    /// pins the API's "as of" date for each one to the same day, so the two can never disagree
    /// about what "today" is.
    /// </remarks>
    [IntegrationFact]
    public async Task Chain_DteCommaSeparatedList_SelectsClosestExpirationPerValue()
    {
        var asOf = new DateOnly(2025, 6, 2);

        var expirations = await Client.Options.GetExpirationsAsync(
            new OptionsExpirationsRequest("AAPL") { Date = asOf });
        AssertSuccess(expirations.StatusCode);
        Assert.NotEmpty(expirations.Values);
        var expirationDates = expirations.Values.Select(expiration => DateOnly.FromDateTime(expiration.DateTime)).ToList();

        int[] targets = [15, 30, 45];
        var candidatesByTarget = targets
            .Select(target => ClosestExpirations(expirationDates, asOf, target))
            .ToList();
        var allCandidates = candidatesByTarget.SelectMany(candidates => candidates).ToHashSet();

        var response = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL")
            {
                Expiration = ExpirationFilter.ForDteExpression("15,30,45"),
                Date = asOf
            });

        AssertSuccess(response.StatusCode);
        Assert.NotEmpty(response.Values);
        var distinctExpirationDates = response.Values
            .Select(contract => DateOnly.FromDateTime(contract.Expiration!.Value.DateTime))
            .Distinct()
            .ToList();

        // Every returned expiration is a nearest candidate for at least one requested value.
        Assert.All(distinctExpirationDates, date => Assert.Contains(date, allCandidates));

        // Each requested value is represented by at least one of its nearest candidates.
        Assert.All(candidatesByTarget, candidates => Assert.Contains(distinctExpirationDates, candidates.Contains));

        // The per-value candidate sets are not all identical, so a server that collapsed the
        // list to a single value cannot satisfy this.
        Assert.True(distinctExpirationDates.Count > 1);
    }

    /// <summary>
    /// A closed <c>dte</c> range returns every expiration whose dte falls within the
    /// bounds, inclusive on both ends — more than the one expiration a single-value dte
    /// would select.
    /// </summary>
    [IntegrationFact]
    public async Task Chain_DteClosedRange_ReturnsOnlyExpirationsWithinBounds()
    {
        var response = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL")
            {
                Expiration = ExpirationFilter.ForDteExpression("0-45")
            });

        AssertSuccess(response.StatusCode);
        Assert.NotEmpty(response.Values);
        Assert.All(response.Values, contract => Assert.InRange(contract.Dte!.Value, 0, 45));
        Assert.True(DistinctExpirations(response.Values).Count > 1);
    }

    /// <summary>
    /// A <c>dte</c> comparison of <c>&gt;=</c> keeps the boundary value and everything
    /// above it — more than the one expiration a single-value dte would select.
    /// </summary>
    [IntegrationFact]
    public async Task Chain_DteGreaterThanOrEqual_KeepsBoundaryAndAbove()
    {
        var response = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL")
            {
                Expiration = ExpirationFilter.ForDteExpression(">=30")
            });

        AssertSuccess(response.StatusCode);
        Assert.NotEmpty(response.Values);
        Assert.All(response.Values, contract => Assert.True(contract.Dte >= 30));
        Assert.True(DistinctExpirations(response.Values).Count > 1);
    }

    /// <summary>
    /// A <c>dte</c> comparison of <c>&lt;</c> excludes the boundary value while <c>&lt;=</c>
    /// keeps it, matching the distinct <c>Lt</c>/<c>Lte</c> operators of
    /// <see cref="StrikeFilter.ComparisonOperator"/> that <c>dte</c> comparisons reuse.
    /// </summary>
    /// <remarks>
    /// Anchored to a fixed historical date (not the wall clock, for the same reason as
    /// <see cref="Chain_DteCommaSeparatedList_SelectsClosestExpirationPerValue"/>) so that the
    /// boundary value used below is one <see cref="GetExpirationsAsync"/> actually reports for
    /// that date, rather than a value a run might happen not to have an expiration at.
    /// </remarks>
    [IntegrationFact]
    public async Task Chain_DteLessThan_ExcludesBoundaryWhileLessThanOrEqualKeepsIt()
    {
        var asOf = new DateOnly(2025, 6, 2);

        var expirations = await Client.Options.GetExpirationsAsync(
            new OptionsExpirationsRequest("AAPL") { Date = asOf });
        AssertSuccess(expirations.StatusCode);
        var dteValues = expirations.Values
            .Select(expiration => DateOnly.FromDateTime(expiration.DateTime).DayNumber - asOf.DayNumber)
            .Distinct()
            .OrderBy(dte => dte)
            .ToList();
        // At least two expirations below the boundary keeps the "<" result from looking like a
        // single collapsed value even though this test's point is the boundary, not multiplicity.
        Assert.True(dteValues.Count >= 3);
        var boundaryDte = dteValues[2];

        var lessThan = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL")
            {
                Expiration = ExpirationFilter.ForDteExpression($"<{boundaryDte}"),
                Date = asOf
            });
        var lessThanOrEqual = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL")
            {
                Expiration = ExpirationFilter.ForDteExpression($"<={boundaryDte}"),
                Date = asOf
            });

        AssertSuccess(lessThan.StatusCode);
        AssertSuccess(lessThanOrEqual.StatusCode);
        Assert.NotEmpty(lessThan.Values);
        Assert.NotEmpty(lessThanOrEqual.Values);

        var lessThanDte = lessThan.Values.Select(contract => contract.Dte).ToHashSet();
        var lessThanOrEqualDte = lessThanOrEqual.Values.Select(contract => contract.Dte).ToHashSet();

        Assert.All(lessThan.Values, contract => Assert.True(contract.Dte < boundaryDte));
        Assert.DoesNotContain(boundaryDte, lessThanDte);
        Assert.Contains(boundaryDte, lessThanOrEqualDte);
        Assert.True(lessThanOrEqualDte.SetEquals(new HashSet<int?>(lessThanDte) { boundaryDte }));
    }

    private static List<DateTimeOffset?> DistinctExpirations(IReadOnlyList<OptionQuote> contracts) =>
        contracts.Select(contract => contract.Expiration).Distinct().ToList();

    /// <summary>
    /// Among the given <paramref name="expirationDates"/>, the one(s) whose days-to-expiry
    /// (from <paramref name="asOf"/>) are closest to <paramref name="targetDte"/>, ties
    /// included.
    /// </summary>
    private static List<DateOnly> ClosestExpirations(
        IReadOnlyList<DateOnly> expirationDates, DateOnly asOf, int targetDte)
    {
        var withDistance = expirationDates
            .Select(expiration => (
                expiration,
                distance: Math.Abs(expiration.DayNumber - asOf.DayNumber - targetDte)))
            .ToList();
        var minDistance = withDistance.Min(item => item.distance);
        return withDistance.Where(item => item.distance == minDistance).Select(item => item.expiration).ToList();
    }

    [IntegrationFact]
    public async Task Lookup_ResolvesOptionSymbol()
    {
        // Derive a currently-listed contract from the chain so the lookup input isn't
        // tied to a hard-coded expiration/strike that expires or delists over time.
        var chain = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL") { Side = OptionSide.Call, StrikeLimit = 1 });
        AssertSuccess(chain.StatusCode);
        var contract = chain.Values[0];
        Assert.NotNull(contract.Expiration);
        Assert.NotNull(contract.Strike);

        var human = FormattableString.Invariant(
            $"AAPL {contract.Expiration.Value:M/d/yyyy} {contract.Strike.Value:0.##} Call");
        var response = await Client.Options.GetLookupAsync(new OptionsLookupRequest(human));

        AssertSuccess(response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(response.Values));
    }

    /// <summary>
    /// <c>model</c> is documented as requiring a historical request ("Without the date parameter,
    /// the request is rejected with a 400"). A request that sets <c>Model</c> but no <c>Date</c>
    /// must be refused, unlike the same call without <c>Model</c>, which succeeds against live
    /// data (see <see cref="Chain_ReturnsExpectedShape"/>).
    /// </summary>
    [IntegrationFact]
    public async Task Chain_WithPricingModelAndNoDate_RejectedAsBadRequest()
    {
        var exception = await Assert.ThrowsAsync<BadRequestException>(() => Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL") { Model = PricingModel.Bsm }));

        Assert.Equal(400, exception.StatusCode);
    }

    /// <summary>
    /// Same date requirement as <see cref="Chain_WithPricingModelAndNoDate_RejectedAsBadRequest"/>,
    /// for the single-contract quotes endpoint ("Without date, from or to, the request is
    /// rejected with a 400").
    /// </summary>
    [IntegrationFact]
    public async Task Quote_WithPricingModelAndNoDate_RejectedAsBadRequest()
    {
        var chain = await Client.Options.GetChainAsync(
            new OptionsChainRequest("AAPL") { Side = OptionSide.Call, StrikeLimit = 1 });
        AssertSuccess(chain.StatusCode);
        var optionSymbol = chain.Values[0].OptionSymbol;
        Assert.False(string.IsNullOrWhiteSpace(optionSymbol));

        var exception = await Assert.ThrowsAsync<BadRequestException>(() => Client.Options.GetQuoteAsync(
            new OptionsQuoteRequest(optionSymbol!) { Model = PricingModel.Bjs }));

        Assert.Equal(400, exception.StatusCode);
    }

    /// <summary>
    /// A fixed historical anchor (not the wall clock, for the same reason as
    /// <see cref="Chain_DteCommaSeparatedList_SelectsClosestExpirationPerValue"/>) used to resolve
    /// a real, already-past expiration date for the <c>model</c> tests below: one where
    /// <c>Date</c> and <c>Expiration</c> can be pinned to the exact same day.
    /// </summary>
    private static readonly DateOnly PricingModelAnchor = new(2025, 6, 2);

    /// <summary>
    /// Resolves the nearest AAPL expiration on or after <see cref="PricingModelAnchor"/>, so the
    /// <c>model</c> tests below can query a contract "on its expiration day" — where the
    /// documented broker-convention patch (and its named-model override) unconditionally applies —
    /// without hard-coding a date <see cref="GetExpirationsAsync"/> might not actually report.
    /// </summary>
    private async Task<DateOnly> ResolveExpirationOnOrAfterAnchorAsync()
    {
        var expirations = await Client.Options.GetExpirationsAsync(
            new OptionsExpirationsRequest("AAPL") { Date = PricingModelAnchor });
        AssertSuccess(expirations.StatusCode);
        Assert.NotEmpty(expirations.Values);
        return expirations.Values.Select(expiration => DateOnly.FromDateTime(expiration.DateTime)).Min();
    }

    /// <summary>
    /// Fetches the at-the-money AAPL contract for the nearest expiration on or after
    /// <see cref="PricingModelAnchor"/>, on its own expiration day, from the chain endpoint once
    /// without a model and once with <paramref name="model"/>.
    /// </summary>
    /// <param name="model">The pricing model of the second request.</param>
    /// <returns>The first row of each response and the expiration date both requests used.</returns>
    private async Task<(OptionQuote ByDefault, OptionQuote WithModel, DateOnly Expiration)> FetchChainRowsWithAndWithoutModelAsync(
        PricingModel model)
    {
        var expiration = await ResolveExpirationOnOrAfterAnchorAsync();

        var byDefault = await Client.Options.GetChainAsync(new OptionsChainRequest("AAPL")
        {
            Date = expiration,
            Expiration = ExpirationFilter.ForDate(expiration),
            StrikeLimit = 1
        });
        AssertSuccess(byDefault.StatusCode);
        Assert.NotEmpty(byDefault.Values);

        var withModel = await Client.Options.GetChainAsync(new OptionsChainRequest("AAPL")
        {
            Date = expiration,
            Expiration = ExpirationFilter.ForDate(expiration),
            StrikeLimit = 1,
            Model = model
        });
        AssertSuccess(withModel.StatusCode);
        Assert.NotEmpty(withModel.Values);

        return (byDefault.Values[0], withModel.Values[0], expiration);
    }

    /// <summary>
    /// <c>model</c> is documented so that naming one bypasses the broker conventions a historical
    /// request otherwise gets ("A named model returns its own output instead") — in particular for
    /// a contract queried on its own expiration day, which otherwise unconditionally gets "its
    /// greeks at expiration" rather than the named model's raw (possibly null) output. Querying the
    /// at-the-money contract for the nearest expiration as of itself, with and without
    /// <paramref name="model"/>, must therefore disagree on <c>Iv</c> or <c>Delta</c> for that
    /// contract — something the unfiltered (no <c>Model</c>) chain call cannot satisfy against
    /// itself.
    /// </summary>
    /// <param name="model">A named pricing model, not <see cref="PricingModel.Default"/>.</param>
    private async Task AssertChainPricingModelChangesIvOrDeltaAsync(PricingModel model)
    {
        var (byDefault, withModel, expiration) = await FetchChainRowsWithAndWithoutModelAsync(model);

        Assert.True(
            withModel.Iv != byDefault.Iv || withModel.Delta != byDefault.Delta,
            $"Model={model} produced the same iv/delta as the default pricing for {withModel.OptionSymbol} on its own expiration day ({expiration:yyyy-MM-dd}).");
    }

    [IntegrationFact]
    public Task Chain_WithPricingModelBsm_ChangesIvOrDeltaOnExpirationDay() =>
        AssertChainPricingModelChangesIvOrDeltaAsync(PricingModel.Bsm);

    [IntegrationFact]
    public Task Chain_WithPricingModelBjs_ChangesIvOrDeltaOnExpirationDay() =>
        AssertChainPricingModelChangesIvOrDeltaAsync(PricingModel.Bjs);

    [IntegrationFact]
    public Task Chain_WithPricingModelCrr_ChangesIvOrDeltaOnExpirationDay() =>
        AssertChainPricingModelChangesIvOrDeltaAsync(PricingModel.Crr);

    [IntegrationFact]
    public Task Chain_WithPricingModelBaw_ChangesIvOrDeltaOnExpirationDay() =>
        AssertChainPricingModelChangesIvOrDeltaAsync(PricingModel.Baw);

    /// <summary>
    /// <c>model=default</c> is documented as the default models, the same as a request without a
    /// model. On the contract's own expiration day, where every named model disagrees with the
    /// default pricing, <see cref="PricingModel.Default"/> must return the same <c>Iv</c> and
    /// <c>Delta</c> as the call without <c>Model</c>.
    /// </summary>
    [IntegrationFact]
    public async Task Chain_WithPricingModelDefault_MatchesNoModelOnExpirationDay()
    {
        var (byDefault, withModel, expiration) = await FetchChainRowsWithAndWithoutModelAsync(PricingModel.Default);

        Assert.True(
            withModel.Iv == byDefault.Iv && withModel.Delta == byDefault.Delta,
            $"Model=Default differs from no model for {withModel.OptionSymbol} on its own expiration day ({expiration:yyyy-MM-dd}): iv {withModel.Iv} vs {byDefault.Iv}, delta {withModel.Delta} vs {byDefault.Delta}.");
    }

    /// <summary>
    /// Fetches the same at-the-money contract as <see cref="FetchChainRowsWithAndWithoutModelAsync"/>
    /// from the single-contract quotes endpoint, once without a model and once with
    /// <paramref name="model"/>.
    /// </summary>
    /// <param name="model">The pricing model of the second request.</param>
    /// <returns>The first row of each response, the option symbol and the expiration date used.</returns>
    private async Task<(OptionQuote ByDefault, OptionQuote WithModel, string OptionSymbol, DateOnly Expiration)> FetchQuoteRowsWithAndWithoutModelAsync(
        PricingModel model)
    {
        var expiration = await ResolveExpirationOnOrAfterAnchorAsync();

        var chain = await Client.Options.GetChainAsync(new OptionsChainRequest("AAPL")
        {
            Date = expiration,
            Expiration = ExpirationFilter.ForDate(expiration),
            StrikeLimit = 1
        });
        AssertSuccess(chain.StatusCode);
        Assert.NotEmpty(chain.Values);
        var optionSymbol = chain.Values[0].OptionSymbol;
        Assert.False(string.IsNullOrWhiteSpace(optionSymbol));

        var byDefault = await Client.Options.GetQuoteAsync(
            new OptionsQuoteRequest(optionSymbol!) { Date = expiration });
        AssertSuccess(byDefault.StatusCode);
        Assert.NotEmpty(byDefault.Values);

        var withModel = await Client.Options.GetQuoteAsync(
            new OptionsQuoteRequest(optionSymbol!) { Date = expiration, Model = model });
        AssertSuccess(withModel.StatusCode);
        Assert.NotEmpty(withModel.Values);

        return (byDefault.Values[0], withModel.Values[0], optionSymbol!, expiration);
    }

    /// <summary>
    /// Same expiration-day override as <see cref="AssertChainPricingModelChangesIvOrDeltaAsync"/>,
    /// for the single-contract quotes endpoint.
    /// </summary>
    /// <param name="model">A named pricing model, not <see cref="PricingModel.Default"/>.</param>
    private async Task AssertQuotePricingModelChangesIvOrDeltaAsync(PricingModel model)
    {
        var (byDefault, withModel, optionSymbol, expiration) = await FetchQuoteRowsWithAndWithoutModelAsync(model);

        Assert.True(
            withModel.Iv != byDefault.Iv || withModel.Delta != byDefault.Delta,
            $"Model={model} produced the same iv/delta as the default pricing for {optionSymbol} on its own expiration day ({expiration:yyyy-MM-dd}).");
    }

    [IntegrationFact]
    public Task Quote_WithPricingModelBsm_ChangesIvOrDeltaOnExpirationDay() =>
        AssertQuotePricingModelChangesIvOrDeltaAsync(PricingModel.Bsm);

    [IntegrationFact]
    public Task Quote_WithPricingModelBjs_ChangesIvOrDeltaOnExpirationDay() =>
        AssertQuotePricingModelChangesIvOrDeltaAsync(PricingModel.Bjs);

    [IntegrationFact]
    public Task Quote_WithPricingModelCrr_ChangesIvOrDeltaOnExpirationDay() =>
        AssertQuotePricingModelChangesIvOrDeltaAsync(PricingModel.Crr);

    [IntegrationFact]
    public Task Quote_WithPricingModelBaw_ChangesIvOrDeltaOnExpirationDay() =>
        AssertQuotePricingModelChangesIvOrDeltaAsync(PricingModel.Baw);

    /// <summary>
    /// Same check as <see cref="Chain_WithPricingModelDefault_MatchesNoModelOnExpirationDay"/>, for
    /// the single-contract quotes endpoint.
    /// </summary>
    [IntegrationFact]
    public async Task Quote_WithPricingModelDefault_MatchesNoModelOnExpirationDay()
    {
        var (byDefault, withModel, optionSymbol, expiration) = await FetchQuoteRowsWithAndWithoutModelAsync(PricingModel.Default);

        Assert.True(
            withModel.Iv == byDefault.Iv && withModel.Delta == byDefault.Delta,
            $"Model=Default differs from no model for {optionSymbol} on its own expiration day ({expiration:yyyy-MM-dd}): iv {withModel.Iv} vs {byDefault.Iv}, delta {withModel.Delta} vs {byDefault.Delta}.");
    }
}
