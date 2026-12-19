using System.Net;
using System.Text.RegularExpressions;
using PriceCompare.Core.Config;
using PriceCompare.Core.Http;
using PriceCompare.Core.Models;
using PriceCompare.Core.Parsing;

namespace PriceCompare.Core.Providers;

/// <summary>
/// Searches one webshop (or comparison site) described in shops.json:
/// search page → product links → JSON-LD on each product page.
/// </summary>
public sealed class JsonLdShopProvider : IOfferProvider
{
    private const int MaxParallelPages = 3;

    private readonly ShopDefinition _shop;
    private readonly IHttpFetcher _http;
    private readonly Regex _linkRx;

    public JsonLdShopProvider(ShopDefinition shop, IHttpFetcher http)
    {
        _shop = shop;
        _http = http;
        _linkRx = new Regex(shop.ProductLinkPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    }

    public string Id => _shop.Id;

    public string Name => _shop.Name;

    public string? CannotSearchReason(SearchContext context) =>
        _shop.ServesCountry(context.Country.Code) ? null : $"doesn't deliver to {context.Country.Name}";

    public async Task<IReadOnlyList<Offer>> SearchAsync(SearchContext context, CancellationToken cancellationToken)
    {
        var searchUrl = _shop.ResolveSearchUrl(context.Country.Code, context.Query)
            ?? throw new InvalidOperationException($"No search URL for {context.Country.Code}.");
        var searchUri = new Uri(searchUrl);

        var searchHtml = await _http.GetStringAsync(searchUri, context.Country.AcceptLanguage, cancellationToken).ConfigureAwait(false);
        var max = Math.Clamp(_shop.MaxProducts ?? context.Settings.MaxProductsPerShop, 1, 10);
        var links = ExtractProductLinks(searchHtml, searchUri).Take(max).ToList();

        if (links.Count == 0)
        {
            // Some shops redirect straight to the product page, or embed product JSON-LD in the results page.
            return ToOffers(JsonLdExtractor.ExtractProducts(searchHtml), searchUri, context);
        }

        using var gate = new SemaphoreSlim(MaxParallelPages);
        var errors = new List<Exception>();

        var tasks = links.Select(async link =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var html = await _http.GetStringAsync(link, context.Country.AcceptLanguage, cancellationToken).ConfigureAwait(false);
                return ToOffers(JsonLdExtractor.ExtractProducts(html), link, context);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lock (errors)
                {
                    errors.Add(ex);
                }

                return (IReadOnlyList<Offer>)[];
            }
            finally
            {
                gate.Release();
            }
        });

        var pages = await Task.WhenAll(tasks).ConfigureAwait(false);

        if (errors.Count == links.Count)
        {
            throw errors[0];
        }

        return pages.SelectMany(p => p).ToList();
    }

    internal IEnumerable<Uri> ExtractProductLinks(string html, Uri baseUri)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in _linkRx.Matches(html))
        {
            var raw = match.Groups.Count > 1 && match.Groups[1].Success ? match.Groups[1].Value : match.Value;
            raw = WebUtility.HtmlDecode(raw);

            if (!Uri.TryCreate(baseUri, raw, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                continue;
            }

            if (seen.Add(uri.GetLeftPart(UriPartial.Path)))
            {
                yield return uri;
            }
        }
    }

    internal IReadOnlyList<Offer> ToOffers(IReadOnlyList<JsonLdProduct> products, Uri pageUri, SearchContext context)
    {
        var product = products.FirstOrDefault(p => p.Offers.Count > 0 || p.LowPrice is > 0);
        if (product is null)
        {
            return [];
        }

        var title = product.Name ?? string.Empty;
        var country = context.Country.Code;

        if (_shop.IsAggregator)
        {
            return AggregatorOffers(product, title, pageUri, country);
        }

        var best = product.Offers
            .Where(o => IsEuro(o.Currency))
            .OrderBy(o => o.InStock == false ? 1 : 0)
            .ThenBy(o => o.Price)
            .FirstOrDefault();

        if (best is null)
        {
            if (product.LowPrice is > 0 && IsEuro(product.LowPriceCurrency))
            {
                var rule = _shop.ResolveShipping(country);
                return
                [
                    new Offer
                    {
                        Source = _shop.Name,
                        Shop = _shop.Name,
                        Title = title,
                        Price = product.LowPrice.Value,
                        ShippingCost = rule?.Calculate(product.LowPrice.Value, null),
                        ShippingNote = rule?.Note,
                        Url = pageUri,
                    },
                ];
            }

            return [];
        }

        var shippingFromPage = MatchShipping(best.Shipping, country);
        var shopRule = _shop.ResolveShipping(country);

        return
        [
            new Offer
            {
                Source = _shop.Name,
                Shop = string.IsNullOrWhiteSpace(best.Seller) || best.Seller.Contains(_shop.Name.Split('.')[0], StringComparison.OrdinalIgnoreCase)
                    ? _shop.Name
                    : $"{_shop.Name} ({best.Seller})",
                Title = title,
                Price = best.Price,
                ShippingCost = shippingFromPage ?? shopRule?.Calculate(best.Price, best.Seller),
                ShippingNote = shippingFromPage.HasValue ? "From product page" : shopRule?.Note,
                InStock = best.InStock,
                Url = pageUri,
            },
        ];
    }

    private IReadOnlyList<Offer> AggregatorOffers(JsonLdProduct product, string title, Uri pageUri, string country)
    {
        var offers = product.Offers
            .Where(o => IsEuro(o.Currency) && !string.IsNullOrWhiteSpace(o.Seller))
            .Select(o =>
            {
                var shipping = MatchShipping(o.Shipping, country);
                return new Offer
                {
                    Source = _shop.Name,
                    Shop = o.Seller!,
                    Title = title,
                    Price = o.Price,
                    ShippingCost = shipping,
                    ShippingNote = shipping.HasValue ? $"Via {_shop.Name}" : $"See {_shop.Name} for shipping",
                    InStock = o.InStock,
                    Url = pageUri,
                };
            })
            .ToList();

        if (offers.Count == 0 && product.LowPrice is > 0 && IsEuro(product.LowPriceCurrency))
        {
            offers.Add(new Offer
            {
                Source = _shop.Name,
                Shop = $"{_shop.Name} (lowest)",
                Title = title,
                Price = product.LowPrice.Value,
                ShippingCost = null,
                ShippingNote = $"Lowest shop price on {_shop.Name}; open for shipping per shop",
                Url = pageUri,
            });
        }

        return offers;
    }

    private static decimal? MatchShipping(IReadOnlyList<JsonLdShipping> shipping, string country)
    {
        var exact = shipping.FirstOrDefault(s => s.Rate.HasValue && string.Equals(s.Country, country, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact.Rate;
        }

        // A single rule without a destination country is assumed to apply everywhere the shop delivers.
        var generic = shipping.Where(s => s.Rate.HasValue && s.Country is null).ToList();
        return generic.Count == 1 ? generic[0].Rate : null;
    }

    private static bool IsEuro(string? currency) =>
        string.IsNullOrWhiteSpace(currency) || string.Equals(currency, "EUR", StringComparison.OrdinalIgnoreCase);
}
