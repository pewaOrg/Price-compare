using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using PriceCompare.Core.Pricing;

namespace PriceCompare.Core.Parsing;

public sealed record JsonLdShipping(string? Country, decimal? Rate);

public sealed record JsonLdOffer(
    decimal Price,
    string? Currency,
    string? Seller,
    bool? InStock,
    string? Url,
    IReadOnlyList<JsonLdShipping> Shipping);

public sealed record JsonLdProduct(
    string? Name,
    string? Url,
    IReadOnlyList<JsonLdOffer> Offers,
    decimal? LowPrice,
    string? LowPriceCurrency,
    IReadOnlyList<string>? Identifiers = null,
    string? Description = null)
{
    /// <summary>True if this product's id, SKU or URL appears in the page URL (picks the right variant on a page).</summary>
    public bool BelongsTo(Uri page)
    {
        var path = page.AbsolutePath.TrimEnd('/');
        if (Url is not null && Uri.TryCreate(page, Url, out var own) && string.Equals(own.AbsolutePath.TrimEnd('/'), path, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return Identifiers?.Any(id => id.Length >= 5 && path.Contains(id, StringComparison.OrdinalIgnoreCase)) == true;
    }
}

/// <summary>
/// Reads schema.org Product / Offer / AggregateOffer data from &lt;script type="application/ld+json"&gt; blocks.
/// Most large webshops publish this for Google, which makes it far more stable than scraping page layout.
/// </summary>
public static partial class JsonLdExtractor
{
    [GeneratedRegex(@"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptRx();

    private static readonly JsonDocumentOptions DocOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64,
    };

    private static readonly string[] ContainerProperties = ["@graph", "mainEntity", "itemListElement", "item", "hasVariant", "object"];

    public static IReadOnlyList<JsonLdProduct> ExtractProducts(string html)
    {
        var products = new List<JsonLdProduct>();
        if (string.IsNullOrEmpty(html))
        {
            return products;
        }

        foreach (Match match in ScriptRx().Matches(html))
        {
            var json = match.Groups[1].Value.Trim();
            if (json.StartsWith("<!--", StringComparison.Ordinal))
            {
                json = json[4..].TrimEnd('-', '>', ' ', '\n', '\r', '\t');
            }

            json = json.Replace("<![CDATA[", string.Empty).Replace("]]>", string.Empty);

            try
            {
                using var doc = JsonDocument.Parse(json, DocOptions);
                Walk(doc.RootElement, products, 0);
            }
            catch (JsonException)
            {
                // Broken JSON-LD on a page is common; ignore that block.
            }
        }

        return products;
    }

    private static void Walk(JsonElement element, List<JsonLdProduct> products, int depth)
    {
        if (depth > 10)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, products, depth + 1);
                }

                break;

            case JsonValueKind.Object:
                if (HasType(element, "Product"))
                {
                    products.Add(ParseProduct(element));
                }

                foreach (var name in ContainerProperties)
                {
                    if (element.TryGetProperty(name, out var child))
                    {
                        Walk(child, products, depth + 1);
                    }
                }

                break;
        }
    }

    private static JsonLdProduct ParseProduct(JsonElement product)
    {
        var offers = new List<JsonLdOffer>();
        decimal? lowPrice = null;
        string? lowCurrency = null;

        if (product.TryGetProperty("offers", out var offersElement))
        {
            CollectOffers(offersElement, offers, ref lowPrice, ref lowCurrency, 0);
        }

        var name = GetString(product, "name");
        var identifiers = new[] { "productID", "sku", "mpn", "gtin13", "@id" }
            .Select(key => GetString(product, key))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!.Contains('#') ? v[(v.LastIndexOf('#') + 1)..] : v!)
            .Distinct()
            .ToList();

        return new JsonLdProduct(
            name is null ? null : WebUtility.HtmlDecode(name).Trim(),
            GetString(product, "url"),
            offers,
            lowPrice,
            lowCurrency,
            identifiers,
            PlainText(GetString(product, "description"), 400));
    }

    private static void CollectOffers(JsonElement element, List<JsonLdOffer> offers, ref decimal? lowPrice, ref string? lowCurrency, int depth)
    {
        if (depth > 5)
        {
            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectOffers(item, offers, ref lowPrice, ref lowCurrency, depth + 1);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (HasType(element, "AggregateOffer"))
        {
            var low = GetDecimal(element, "lowPrice");
            if (low is > 0 && (lowPrice is null || low < lowPrice))
            {
                lowPrice = low;
                lowCurrency = GetString(element, "priceCurrency");
            }

            if (element.TryGetProperty("offers", out var nested))
            {
                CollectOffers(nested, offers, ref lowPrice, ref lowCurrency, depth + 1);
            }

            return;
        }

        var price = GetDecimal(element, "price");
        var currency = GetString(element, "priceCurrency");

        if (price is null && element.TryGetProperty("priceSpecification", out var spec))
        {
            var first = spec.ValueKind == JsonValueKind.Array ? spec.EnumerateArray().FirstOrDefault() : spec;
            if (first.ValueKind == JsonValueKind.Object)
            {
                price = GetDecimal(first, "price");
                currency ??= GetString(first, "priceCurrency");
            }
        }

        if (price is not > 0)
        {
            return;
        }

        offers.Add(new JsonLdOffer(
            price.Value,
            currency,
            GetSeller(element),
            ParseAvailability(GetString(element, "availability")),
            GetString(element, "url"),
            ParseShipping(element)));
    }

    private static string? GetSeller(JsonElement offer)
    {
        if (!offer.TryGetProperty("seller", out var seller))
        {
            return null;
        }

        var name = seller.ValueKind switch
        {
            JsonValueKind.String => seller.GetString(),
            JsonValueKind.Object => GetString(seller, "name"),
            JsonValueKind.Array => seller.EnumerateArray().Select(s => s.ValueKind == JsonValueKind.Object ? GetString(s, "name") : null).FirstOrDefault(n => n is not null),
            _ => null,
        };

        return name is null ? null : WebUtility.HtmlDecode(name).Trim();
    }

    internal static bool? ParseAvailability(string? availability)
    {
        if (string.IsNullOrWhiteSpace(availability))
        {
            return null;
        }

        if (availability.Contains("OutOfStock", StringComparison.OrdinalIgnoreCase)
            || availability.Contains("SoldOut", StringComparison.OrdinalIgnoreCase)
            || availability.Contains("Discontinued", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (availability.Contains("InStock", StringComparison.OrdinalIgnoreCase)
            || availability.Contains("LimitedAvailability", StringComparison.OrdinalIgnoreCase)
            || availability.Contains("OnlineOnly", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return null;
    }

    private static IReadOnlyList<JsonLdShipping> ParseShipping(JsonElement offer)
    {
        if (!offer.TryGetProperty("shippingDetails", out var details))
        {
            return [];
        }

        var result = new List<JsonLdShipping>();
        var items = AsItems(details);

        foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object))
        {
            decimal? rate = null;
            if (item.TryGetProperty("shippingRate", out var shippingRate))
            {
                rate = shippingRate.ValueKind == JsonValueKind.Object
                    ? GetDecimal(shippingRate, "value") ?? GetDecimal(shippingRate, "price")
                    : ReadDecimal(shippingRate);
            }

            var countries = new List<string?>();
            if (item.TryGetProperty("shippingDestination", out var destination))
            {
                var destinations = AsItems(destination);
                foreach (var d in destinations.Where(x => x.ValueKind == JsonValueKind.Object))
                {
                    if (d.TryGetProperty("addressCountry", out var country))
                    {
                        countries.AddRange(ReadCountries(country));
                    }
                }
            }

            if (countries.Count == 0)
            {
                countries.Add(null);
            }

            result.AddRange(countries.Select(c => new JsonLdShipping(c, rate)));
        }

        return result;
    }

    private static IEnumerable<JsonElement> AsItems(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray().ToList() : new List<JsonElement> { element };

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRx();

    internal static string? PlainText(string? html, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var text = Regex.Replace(WebUtility.HtmlDecode(TagRx().Replace(html, " ")), @"\s+", " ").Trim();
        return text.Length > maxLength ? text[..maxLength] : text;
    }

    private static IEnumerable<string?> ReadCountries(JsonElement country) => country.ValueKind switch
    {
        JsonValueKind.String => [country.GetString()],
        JsonValueKind.Object => [GetString(country, "name") ?? GetString(country, "identifier")],
        JsonValueKind.Array => country.EnumerateArray().SelectMany(ReadCountries),
        _ => [],
    };

    private static bool HasType(JsonElement element, string type)
    {
        if (!element.TryGetProperty("@type", out var t))
        {
            return false;
        }

        return t.ValueKind switch
        {
            JsonValueKind.String => TypeMatches(t.GetString(), type),
            JsonValueKind.Array => t.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && TypeMatches(x.GetString(), type)),
            _ => false,
        };
    }

    private static bool TypeMatches(string? value, string type)
    {
        if (value is null)
        {
            return false;
        }

        var slash = value.LastIndexOfAny(['/', ':']);
        var bare = slash >= 0 ? value[(slash + 1)..] : value;
        return string.Equals(bare, type, StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.Array => value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).FirstOrDefault(),
            JsonValueKind.Object => GetString(value, "@id"),
            _ => null,
        };
    }

    private static decimal? GetDecimal(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) ? ReadDecimal(value) : null;

    private static decimal? ReadDecimal(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetDecimal(out var d) => d,
        JsonValueKind.String => PriceParser.ParseOrNull(value.GetString()),
        _ => null,
    };
}
