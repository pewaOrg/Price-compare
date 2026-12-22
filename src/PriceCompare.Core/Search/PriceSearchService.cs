using System.Diagnostics;
using PriceCompare.Core.Config;
using PriceCompare.Core.Models;
using PriceCompare.Core.Providers;

namespace PriceCompare.Core.Search;

/// <summary>Runs all providers in parallel, each with its own time limit, and merges the results.</summary>
public sealed class PriceSearchService(IEnumerable<IOfferProvider> providers)
{
    private readonly IReadOnlyList<IOfferProvider> _providers = providers.ToList();

    public IReadOnlyList<IOfferProvider> Providers => _providers;

    /// <param name="progress">Reports each provider as soon as it finishes (offers already filtered).</param>
    public async Task<SearchOutcome> SearchAsync(
        string query,
        AppSettings settings,
        IProgress<ProviderResult>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ArgumentException("Enter a search term.", nameof(query));
        }

        var context = new SearchContext(query.Trim(), Countries.Get(settings.Country), settings);
        var active = _providers.Where(p => settings.IsProviderEnabled(p.Id)).ToList();

        var results = await Task.WhenAll(active.Select(p => RunProviderAsync(p, context, progress, cancellationToken)))
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        var merged = Merge(results.SelectMany(r => r.Offers));
        var kept = settings.HidePriceOutliers ? WithoutPriceOutliers(merged) : merged;

        return new SearchOutcome(context.Query, context.Country, kept, results, merged.Count - kept.Count);
    }

    private static async Task<ProviderResult> RunProviderAsync(
        IOfferProvider provider,
        SearchContext context,
        IProgress<ProviderResult>? progress,
        CancellationToken cancellationToken)
    {
        ProviderResult result;
        var stopwatch = Stopwatch.StartNew();

        var reason = provider.CannotSearchReason(context);
        if (reason is not null)
        {
            result = new ProviderResult(provider.Id, provider.Name, ProviderState.Skipped, [], TimeSpan.Zero, reason);
        }
        else
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(context.Settings.TimeoutSeconds, 5, 120)));

            try
            {
                // Yield so a provider that does synchronous work up front can't block the others.
                await Task.Yield();
                var offers = await provider.SearchAsync(context, timeout.Token).ConfigureAwait(false);
                var priced = offers.Where(o => o.Price > 0).ToList();

                var relevant = context.Settings.HideUnrelatedResults
                    ? priced.Where(o => Relevance.Matches(context.Query, o)).ToList()
                    : priced;
                var kept = context.Settings.HideAccessories
                    ? relevant.Where(o => !Relevance.LooksLikeAccessory(context.Query, o.Title)).ToList()
                    : relevant;

                var notes = new List<string>();
                if (priced.Count > relevant.Count)
                {
                    notes.Add($"{priced.Count - relevant.Count} unrelated hidden");
                }

                if (relevant.Count > kept.Count)
                {
                    notes.Add($"{relevant.Count - kept.Count} accessories hidden");
                }

                result = new ProviderResult(provider.Id, provider.Name, ProviderState.Ok, kept, stopwatch.Elapsed,
                    notes.Count == 0 ? null : string.Join(", ", notes));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                result = new ProviderResult(provider.Id, provider.Name, ProviderState.Cancelled, [], stopwatch.Elapsed);
            }
            catch (OperationCanceledException)
            {
                result = new ProviderResult(provider.Id, provider.Name, ProviderState.TimedOut, [], stopwatch.Elapsed,
                    $"no answer within {context.Settings.TimeoutSeconds}s");
            }
            catch (Exception ex)
            {
                result = new ProviderResult(provider.Id, provider.Name, ProviderState.Failed, [], stopwatch.Elapsed, ex.Message);
            }
        }

        progress?.Report(result);
        return result;
    }

    public const decimal OutlierFactor = 3m;

    /// <summary>
    /// Drops offers costing more than 3x the lower-quartile price. A search for a CPU also finds complete PCs
    /// with that CPU; those sit far above the cluster of real offers. Needs at least 4 offers to judge.
    /// </summary>
    public static IReadOnlyList<Offer> WithoutPriceOutliers(IReadOnlyList<Offer> offers)
    {
        if (offers.Count < 4)
        {
            return offers;
        }

        var prices = offers.Select(o => o.Price).Order().ToList();
        var lowerQuartile = prices[(prices.Count - 1) / 4];
        var limit = lowerQuartile * OutlierFactor;
        return offers.Where(o => o.Price <= limit).ToList();
    }

    /// <summary>Removes duplicates (same shop + same link) and sorts by total price, unknown shipping last on ties.</summary>
    public static IReadOnlyList<Offer> Merge(IEnumerable<Offer> offers) =>
        offers
            .GroupBy(o => (Shop: o.Shop.Trim().ToLowerInvariant(), Url: o.Url?.GetLeftPart(UriPartial.Path) ?? o.Title))
            .Select(g => g.OrderBy(o => o.Total).First())
            .OrderBy(o => o.Total)
            .ThenByDescending(o => o.ShippingKnown)
            .ThenBy(o => o.Shop, StringComparer.OrdinalIgnoreCase)
            .ToList();
}
