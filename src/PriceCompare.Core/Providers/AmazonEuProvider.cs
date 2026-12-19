using System.Net;
using System.Text.RegularExpressions;
using PriceCompare.Core.Config;
using PriceCompare.Core.Http;
using PriceCompare.Core.Models;
using PriceCompare.Core.Pricing;

namespace PriceCompare.Core.Providers;

/// <summary>
/// Hagglezon-style comparison: find the product's ASIN on the local Amazon store,
/// then look up the same ASIN on every European Amazon store and add shipping to the delivery country.
/// </summary>
public sealed partial class AmazonEuProvider(AmazonConfig config, IHttpFetcher http) : IOfferProvider
{
    public const string ProviderId = "amazon-eu";

    private const int MaxParallelPages = 3;

    [GeneratedRegex(@"data-asin=""([A-Z0-9]{10})""")]
    private static partial Regex AsinRx();

    [GeneratedRegex(@"<span[^>]*id=""productTitle""[^>]*>(.*?)</span>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex TitleRx();

    // Hidden add-to-cart field: the most stable place Amazon exposes the buy-box price.
    [GeneratedRegex(@"customerVisiblePrice\]\[amount\]""\s+value=""([\d.]+)""")]
    private static partial Regex CartPriceRx();

    [GeneratedRegex(@"id=""(?:corePrice_feature_div|corePriceDisplay_desktop_feature_div|apex_desktop|price_inside_buybox|priceblock_ourprice)""", RegexOptions.IgnoreCase)]
    private static partial Regex PriceBlockRx();

    [GeneratedRegex(@"<span class=""a-offscreen"">\s*([^<]+?)\s*</span>")]
    private static partial Regex OffscreenRx();

    [GeneratedRegex(@"validateCaptcha|api-services-support@amazon\.com|Robot Check", RegexOptions.IgnoreCase)]
    private static partial Regex CaptchaRx();

    [GeneratedRegex(@"id=""outOfStock""|id=""availability""[^>]*>\s*<span[^>]*>\s*(Momenteel niet verkrijgbaar|Derzeit nicht verfügbar|Actuellement indisponible|Currently unavailable|Non disponibile|No disponible)", RegexOptions.IgnoreCase)]
    private static partial Regex OutOfStockRx();

    public string Id => ProviderId;

    public string Name => "Amazon EU (Hagglezon-style)";

    public string? CannotSearchReason(SearchContext context) =>
        config.Stores.Any(s => ShopDefinition.Lookup(s.Shipping, context.Country.Code) is not null)
            ? null
            : $"no Amazon store configured for {context.Country.Name}";

    public async Task<IReadOnlyList<Offer>> SearchAsync(SearchContext context, CancellationToken cancellationToken)
    {
        var country = context.Country;
        var searchDomain = ShopDefinition.Lookup(config.SearchStore, country.Code) ?? "amazon.de";
        var searchUri = new Uri($"https://www.{searchDomain}/s?k={Uri.EscapeDataString(context.Query)}");

        var searchHtml = await http.GetStringAsync(searchUri, country.AcceptLanguage, cancellationToken).ConfigureAwait(false);
        if (CaptchaRx().IsMatch(searchHtml))
        {
            throw new BlockedException("Amazon showed a bot check. Try again later.");
        }

        var asins = ExtractAsins(searchHtml).Take(Math.Clamp(config.MaxProducts, 1, 5)).ToList();
        if (asins.Count == 0)
        {
            // A real results page (even with zero hits) is large; a tiny page is a bot check / "continue shopping" interstitial.
            if (IsInterstitial(searchHtml))
            {
                throw new BlockedException("Amazon returned a bot-check page instead of results. Try again later.");
            }

            return [];
        }

        var stores = config.Stores
            .Select(s => (Store: s, Rule: ShopDefinition.Lookup(s.Shipping, country.Code)))
            .Where(x => x.Rule is not null)
            .ToList();

        using var gate = new SemaphoreSlim(MaxParallelPages);
        var blocked = 0;
        var attempts = 0;

        var tasks = asins.SelectMany(asin => stores.Select(async entry =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Interlocked.Increment(ref attempts);
                var productUri = new Uri($"https://www.{entry.Store.Domain}/dp/{asin}");
                var html = await http.GetStringAsync(productUri, country.AcceptLanguage, cancellationToken).ConfigureAwait(false);

                if (CaptchaRx().IsMatch(html))
                {
                    Interlocked.Increment(ref blocked);
                    return null;
                }

                var page = ParseProductPage(html);
                if (page.Price is not > 0)
                {
                    return null;
                }

                return new Offer
                {
                    Source = "Amazon EU",
                    Shop = entry.Store.Domain,
                    Title = page.Title ?? asin,
                    Price = page.Price.Value,
                    ShippingCost = entry.Rule!.Calculate(page.Price.Value, null),
                    ShippingNote = entry.Rule.Note,
                    InStock = page.InStock,
                    Url = productUri,
                    CompareUrl = new Uri($"https://www.hagglezon.com/en/s/{asin}"),
                };
            }
            catch (FetchException)
            {
                // 404 = product not sold on that store; 503 = throttled. Either way: no offer from this store.
                return null;
            }
            finally
            {
                gate.Release();
            }
        }));

        var offers = (await Task.WhenAll(tasks).ConfigureAwait(false)).OfType<Offer>().ToList();

        if (offers.Count == 0 && attempts > 0 && blocked == attempts)
        {
            throw new BlockedException("Amazon showed a bot check. Try again later.");
        }

        // Use one title per ASIN so the same product reads the same across stores (local store title wins).
        return offers;
    }

    internal static bool IsInterstitial(string html) =>
        html.Length < 30_000 && !html.Contains("s-search-result", StringComparison.Ordinal);

    internal static IEnumerable<string> ExtractAsins(string html) =>
        AsinRx().Matches(html).Select(m => m.Groups[1].Value).Distinct();

    internal static (string? Title, decimal? Price, bool? InStock) ParseProductPage(string html)
    {
        var titleMatch = TitleRx().Match(html);
        var title = titleMatch.Success ? WebUtility.HtmlDecode(Regex.Replace(titleMatch.Groups[1].Value, @"\s+", " ")).Trim() : null;

        decimal? price = null;
        var cart = CartPriceRx().Match(html);
        if (cart.Success && decimal.TryParse(cart.Groups[1].Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var cartPrice))
        {
            price = cartPrice;
        }
        else
        {
            var block = PriceBlockRx().Match(html);
            if (block.Success)
            {
                var offscreen = OffscreenRx().Match(html, block.Index);
                if (offscreen.Success && offscreen.Index - block.Index < 20_000)
                {
                    price = PriceParser.ParseOrNull(WebUtility.HtmlDecode(offscreen.Groups[1].Value));
                }
            }
        }

        bool? inStock = OutOfStockRx().IsMatch(html) ? false : price.HasValue ? true : null;
        return (string.IsNullOrWhiteSpace(title) ? null : title, price, inStock);
    }
}
