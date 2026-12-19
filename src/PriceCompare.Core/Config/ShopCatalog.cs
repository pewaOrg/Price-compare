using System.Reflection;
using System.Text.Json;
using PriceCompare.Core.Pricing;

namespace PriceCompare.Core.Config;

/// <summary>A webshop that is searched by opening its search page and reading product pages' JSON-LD.</summary>
public sealed class ShopDefinition
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// True for comparison sites (e.g. Tweakers): offers on the product page belong to other sellers.
    /// </summary>
    public bool IsAggregator { get; set; }

    /// <summary>Search URL per delivery country; "*" applies to any country. {query} is replaced by the search text.</summary>
    public Dictionary<string, string> SearchUrls { get; set; } = [];

    /// <summary>Regex that finds product links on the search page. Group 1 (or the whole match) is the URL.</summary>
    public string ProductLinkPattern { get; set; } = "";

    /// <summary>Overrides the global "products per shop" setting.</summary>
    public int? MaxProducts { get; set; }

    /// <summary>Shipping rule per delivery country; "*" applies to any country. A country without a rule = shop doesn't deliver there.</summary>
    public Dictionary<string, ShippingRule> Shipping { get; set; } = [];

    public string? Notes { get; set; }

    public string? ResolveSearchUrl(string country, string query)
    {
        var template = Lookup(SearchUrls, country);
        return template?.Replace("{query}", Uri.EscapeDataString(query), StringComparison.OrdinalIgnoreCase);
    }

    public ShippingRule? ResolveShipping(string country) => Lookup(Shipping, country);

    public bool ServesCountry(string country) =>
        Lookup(SearchUrls, country) is not null
        && (IsAggregator || ResolveShipping(country) is not null);

    internal static T? Lookup<T>(Dictionary<string, T> map, string country) where T : class
    {
        foreach (var (key, value) in map)
        {
            if (string.Equals(key, country, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return map.TryGetValue("*", out var fallback) ? fallback : null;
    }
}

public sealed class AmazonStore
{
    /// <summary>Host without www, e.g. "amazon.com.be".</summary>
    public string Domain { get; set; } = "";

    public Dictionary<string, ShippingRule> Shipping { get; set; } = [];
}

/// <summary>Compares one Amazon product (ASIN) across the European Amazon stores, like Hagglezon does.</summary>
public sealed class AmazonConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Which store is used to find the product (ASIN), per delivery country; "*" as fallback.</summary>
    public Dictionary<string, string> SearchStore { get; set; } = [];

    public int MaxProducts { get; set; } = 2;

    public List<AmazonStore> Stores { get; set; } = [];
}

public sealed class ShopCatalogFile
{
    public List<ShopDefinition> Shops { get; set; } = [];

    public AmazonConfig Amazon { get; set; } = new();
}

public static class ShopCatalog
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    public static string DefaultJson()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PriceCompare.Core.shops.default.json")
            ?? throw new InvalidOperationException("Embedded shops.default.json is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static ShopCatalogFile LoadDefault() => Parse(DefaultJson());

    public static ShopCatalogFile Parse(string json)
    {
        var catalog = JsonSerializer.Deserialize<ShopCatalogFile>(json, JsonOptions)
            ?? throw new InvalidDataException("shops.json is empty.");

        foreach (var shop in catalog.Shops)
        {
            if (string.IsNullOrWhiteSpace(shop.Id) || string.IsNullOrWhiteSpace(shop.Name))
            {
                throw new InvalidDataException("Every shop in shops.json needs an id and a name.");
            }

            if (shop.Enabled && string.IsNullOrWhiteSpace(shop.ProductLinkPattern))
            {
                throw new InvalidDataException($"Shop '{shop.Id}' has no productLinkPattern.");
            }

            try
            {
                _ = new System.Text.RegularExpressions.Regex(shop.ProductLinkPattern);
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException($"Shop '{shop.Id}' has an invalid productLinkPattern: {ex.Message}");
            }
        }

        var duplicate = catalog.Shops.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidDataException($"Shop id '{duplicate.Key}' is used more than once in shops.json.");
        }

        return catalog;
    }
}
