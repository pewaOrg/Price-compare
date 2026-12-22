using System.Text.Json.Serialization;

namespace PriceCompare.Core.Config;

public sealed class AppSettings
{
    /// <summary>Delivery country (ISO code). Shipping costs are calculated for this country.</summary>
    public string Country { get; set; } = "BE";

    /// <summary>How many product pages to open per shop for one search.</summary>
    public int MaxProductsPerShop { get; set; } = 3;

    /// <summary>Per-source time limit.</summary>
    public int TimeoutSeconds { get; set; } = 25;

    /// <summary>Hide results whose title doesn't contain most of the search words.</summary>
    public bool HideUnrelatedResults { get; set; } = true;

    /// <summary>Hide third-party accessories and spare parts made to fit the product ("filter geschikt voor ...").</summary>
    public bool HideAccessories { get; set; } = true;

    /// <summary>
    /// Hide offers priced over 3x the typical price for the search: complete PCs, bundles and sets that
    /// merely contain the searched product.
    /// </summary>
    public bool HidePriceOutliers { get; set; } = true;

    /// <summary>Provider ids switched off in Settings.</summary>
    public List<string> DisabledProviders { get; set; } = [];

    /// <summary>SerpApi key for Google Shopping. Persisted encrypted by the app, never in plain JSON.</summary>
    [JsonIgnore]
    public string? SerpApiKey { get; set; }

    public bool IsProviderEnabled(string providerId) =>
        !DisabledProviders.Contains(providerId, StringComparer.OrdinalIgnoreCase);

    public AppSettings Clone() => new()
    {
        Country = Country,
        MaxProductsPerShop = MaxProductsPerShop,
        TimeoutSeconds = TimeoutSeconds,
        HideUnrelatedResults = HideUnrelatedResults,
        HidePriceOutliers = HidePriceOutliers,
        HideAccessories = HideAccessories,
        DisabledProviders = [.. DisabledProviders],
        SerpApiKey = SerpApiKey,
    };
}
