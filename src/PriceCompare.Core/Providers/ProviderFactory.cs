using PriceCompare.Core.Config;
using PriceCompare.Core.Http;

namespace PriceCompare.Core.Providers;

public static class ProviderFactory
{
    /// <summary>All providers defined by the catalog, whether or not they are switched off in settings.</summary>
    public static IReadOnlyList<IOfferProvider> CreateAll(ShopCatalogFile catalog, IHttpFetcher http)
    {
        var providers = new List<IOfferProvider> { new SerpApiGoogleShoppingProvider(http) };

        if (catalog.Amazon.Enabled && catalog.Amazon.Stores.Count > 0)
        {
            providers.Add(new AmazonEuProvider(catalog.Amazon, http));
        }

        providers.AddRange(catalog.Shops.Where(s => s.Enabled).Select(s => new JsonLdShopProvider(s, http)));
        return providers;
    }
}
