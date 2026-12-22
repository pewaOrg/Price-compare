using System.Net;
using System.Text.RegularExpressions;
using PriceCompare.Core.Config;
using PriceCompare.Core.Http;
using PriceCompare.Core.Models;
using PriceCompare.Core.Parsing;
using PriceCompare.Core.Pricing;
using PriceCompare.Core.Search;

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
    private readonly Regex? _linkRx;
    private readonly Regex? _resultRx;
    private readonly Regex? _matchTextRx;

    public JsonLdShopProvider(ShopDefinition shop, IHttpFetcher http)
    {
        _shop = shop;
        _http = http;
        if (!string.IsNullOrWhiteSpace(shop.ProductLinkPattern))
        {
            _linkRx = new Regex(shop.ProductLinkPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }

        if (!string.IsNullOrWhiteSpace(shop.MatchTextPattern))
        {
            _matchTextRx = new Regex(shop.MatchTextPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(2));
        }

        if (!string.IsNullOrWhiteSpace(shop.SearchResultPattern))
        {
            _resultRx = new Regex(shop.SearchResultPattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(5));
        }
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

        if (_resultRx is not null)
        {
            return ParseSearchResults(searchHtml, searchUri, context);
        }

        var max = Math.Clamp(_shop.MaxProducts ?? context.Settings.MaxProductsPerShop, 1, 10);
        var links = RankLinks(ExtractProductLinks(searchHtml, searchUri), context, max);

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
                var offers = ToOffers(JsonLdExtractor.ExtractProducts(html), link, context);
                var extra = ExtraMatchText(html);
                return extra is null
                    ? offers
                    : offers.Select(o => o with { MatchText = $"{o.MatchText} {extra}".Trim() }).ToList();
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

    /// <summary>
    /// For sites whose search page already lists title + price per product (e.g. idealo, whose product
    /// pages are behind a bot check). SearchResultPattern needs named groups url, title and price.
    /// </summary>
    internal IReadOnlyList<Offer> ParseSearchResults(string html, Uri searchUri, SearchContext context)
    {
        var offers = new List<Offer>();
        var rule = _shop.ResolveShipping(context.Country.Code);

        foreach (Match m in _resultRx!.Matches(html))
        {
            if (!PriceParser.TryParse(WebUtility.HtmlDecode(m.Groups["price"].Value), out var price) || price <= 0)
            {
                continue;
            }

            var title = WebUtility.HtmlDecode(m.Groups["title"].Value).Trim();
            Uri.TryCreate(searchUri, WebUtility.HtmlDecode(m.Groups["url"].Value), out var url);

            offers.Add(new Offer
            {
                Source = _shop.Name,
                Shop = _shop.IsAggregator ? $"{_shop.Name} (lowest)" : _shop.Name,
                Title = title,
                Price = price,
                ShippingCost = _shop.IsAggregator ? null : rule?.Calculate(price, null),
                ShippingNote = _shop.IsAggregator ? $"Lowest price on {_shop.Name}; open for shops and shipping" : rule?.Note,
                Url = url,
            });

            if (offers.Count >= 20)
            {
                break;
            }
        }

        return offers;
    }

    private string? ExtraMatchText(string html)
    {
        var m = _matchTextRx?.Match(html);
        return m is { Success: true } ? JsonLdExtractor.PlainText(m.Groups[1].Value, 400) : null;
    }

    /// <summary>
    /// Chooses which product pages to open. Product URLs usually contain the product name
    /// ("/p/kleanburg-filter-geschikt-voor-miele-hx1/..."), so:
    /// obvious accessories are skipped, near-identical links (the same PC in six configurations) count once,
    /// links whose name matches the search fill all but one slot, and the last slot goes to the shop's own
    /// best-ranked other result, which catches products named by part number ("amd-100-100000651pof").
    /// </summary>
    internal static IReadOnlyList<Uri> RankLinks(IEnumerable<Uri> links, SearchContext context, int max)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = links
            .Select(uri => (Uri: uri, Slug: SlugText(uri)))
            .Where(x => !context.Settings.HideAccessories || !Relevance.LooksLikeAccessory(context.Query, x.Slug))
            .Where(x => seen.Add(x.Slug.Length > 45 ? x.Slug[..45] : x.Slug))
            .ToList();

        var matching = candidates
            .Where(x => Relevance.Matches(context.Query, x.Slug))
            .Take(Math.Max(1, max - 1))
            .ToList();

        var others = candidates.Except(matching).Take(max - matching.Count);
        return matching.Concat(others).Select(x => x.Uri).ToList();
    }

    private static string SlugText(Uri uri)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var slug = path[(path.LastIndexOf("/p/", StringComparison.Ordinal) is var p and >= 0 ? p + 3 : 0)..];
        slug = slug.Replace("/product/", " ", StringComparison.Ordinal);
        return string.Join(' ', Relevance.Tokenize(slug));
    }

    internal IEnumerable<Uri> ExtractProductLinks(string html, Uri baseUri)
    {
        if (_linkRx is null)
        {
            yield break;
        }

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
        var candidates = products.Where(p => p.Offers.Count > 0 || p.LowPrice is > 0).ToList();

        // Product pages often carry several products (variants, "also bought"): prefer the one this page is about.
        var product = candidates.FirstOrDefault(p => p.BelongsTo(pageUri))
                      ?? candidates.FirstOrDefault(p => Relevance.Matches(context.Query, p.Name ?? string.Empty))
                      ?? candidates.FirstOrDefault();
        if (product is null)
        {
            return [];
        }

        var matchText = product.Description;

        var title = product.Name ?? string.Empty;
        var country = context.Country.Code;

        if (_shop.IsAggregator)
        {
            return AggregatorOffers(product, title, pageUri, country)
                .Select(o => o with { MatchText = matchText })
                .ToList();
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
                        MatchText = matchText,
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
                MatchText = matchText,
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
