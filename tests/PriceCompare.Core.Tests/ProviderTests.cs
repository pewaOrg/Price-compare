using PriceCompare.Core.Config;
using PriceCompare.Core.Models;
using PriceCompare.Core.Pricing;
using PriceCompare.Core.Providers;
using PriceCompare.Core.Search;

namespace PriceCompare.Core.Tests;

public static class ProviderTests
{
    private static ShopDefinition Bol() => ShopCatalog.LoadDefault().Shops.Single(s => s.Id == "bol");

    [Test]
    public static void DefaultCatalogLoadsAndIsValid()
    {
        var catalog = ShopCatalog.LoadDefault();
        Assert.True(catalog.Shops.Count >= 5);
        Assert.True(catalog.Shops.Any(s => s.IsAggregator));
        Assert.True(catalog.Shops.Single(s => s.Id == "idealo-de").ServesCountry("BE"));
        Assert.True(catalog.Shops.Single(s => s.Id == "idealo-de").ServesCountry("DE"));
        Assert.True(catalog.Amazon.Stores.Count >= 4);
        Assert.Equal("amazon.com.be", ShopDefinition.Lookup(catalog.Amazon.SearchStore, "BE"));
        Assert.Equal("amazon.de", ShopDefinition.Lookup(catalog.Amazon.SearchStore, "LU"));

        var bol = catalog.Shops.Single(s => s.Id == "bol");
        Assert.True(bol.ServesCountry("BE"));
        Assert.False(bol.ServesCountry("DE"));
        Assert.Equal("https://www.bol.com/be/nl/s/?searchtext=mx%20master%203s", bol.ResolveSearchUrl("be", "mx master 3s"));
    }

    [Test]
    public static async Task InvalidCatalogIsRejected()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Task.FromResult(ShopCatalog.Parse("""{"shops":[{"id":"x","name":"X","productLinkPattern":"(unclosed"}]}""")));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Task.FromResult(ShopCatalog.Parse("""{"shops":[{"id":"x","name":"X","productLinkPattern":"a"},{"id":"X","name":"Y","productLinkPattern":"a"}]}""")));
    }

    [Test]
    public static void DefaultPatternsMatchTypicalProductLinks()
    {
        var catalog = ShopCatalog.LoadDefault();
        var http = new FakeFetcher();

        (string Id, string Base, string Html, string Expected)[] cases =
        [
            ("bol", "https://www.bol.com/be/nl/s/?searchtext=x",
                "<a href=\"/be/nl/p/logitech-mx-master-3s/9300000096293716/?bltgh=abc\">", "https://www.bol.com/be/nl/p/logitech-mx-master-3s/9300000096293716/"),
            ("coolblue", "https://www.coolblue.be/nl/zoeken?query=x",
                "<a href=\"/nl/product/912345/logitech-mx-master-3s-grafiet.html\">", "https://www.coolblue.be/nl/product/912345/logitech-mx-master-3s-grafiet.html"),
            ("mediamarkt-be", "https://www.mediamarkt.be/nl/search.html?query=x",
                "<a href=\"/nl/product/_logitech-mx-master-3s-1234567.html\">", "https://www.mediamarkt.be/nl/product/_logitech-mx-master-3s-1234567.html"),
            ("alternate-be", "https://www.alternate.be/listing.xhtml?q=x",
                "<a href=\"https://www.alternate.be/Logitech/MX-Master-3S/html/product/1823456\">", "https://www.alternate.be/Logitech/MX-Master-3S/html/product/1823456"),
            ("tweakers", "https://tweakers.net/pricewatch/zoeken/?keyword=x",
                "<a href=\"https://tweakers.net/pricewatch/1851742/logitech-mx-master-3s-grafiet.html\">", "https://tweakers.net/pricewatch/1851742/logitech-mx-master-3s-grafiet.html"),
            ("idealo-de", "https://www.idealo.de/preisvergleich/MainSearchProductCategory.html?q=x",
                "<a href=\"/preisvergleich/OffersOfProduct/201853413_-mx-master-3s-logitech.html\">", "https://www.idealo.de/preisvergleich/OffersOfProduct/201853413_-mx-master-3s-logitech.html"),
        ];

        foreach (var (id, baseUrl, html, expected) in cases)
        {
            var provider = new JsonLdShopProvider(catalog.Shops.Single(s => s.Id == id), http);
            var links = provider.ExtractProductLinks(html, new Uri(baseUrl)).ToList();
            Assert.Equal(1, links.Count, $"{id} link count");
            Assert.Equal(expected, links[0].GetLeftPart(UriPartial.Path), id);
        }
    }

    [Test]
    public static async Task ShopProviderFollowsLinksAndAppliesShippingRule()
    {
        const string search = """
            <a href="/be/nl/p/logitech-mx-master-3s/9300000096293716/">MX</a>
            <a href="/be/nl/p/logitech-mx-master-3s/9300000096293716/#reviews">dup</a>
            <a href="/be/nl/p/logitech-mx-keys/9300000011111111/">Keys</a>
            """;
        const string cheapPage = """
            <script type="application/ld+json">{"@type":"Product","name":"Logitech MX Master 3S muis",
              "offers":{"@type":"Offer","price":19.99,"priceCurrency":"EUR","seller":{"name":"bol"},"availability":"InStock"}}</script>
            """;
        const string partnerPage = """
            <script type="application/ld+json">{"@type":"Product","name":"Logitech MX Keys",
              "offers":{"@type":"Offer","price":15,"priceCurrency":"EUR","seller":{"name":"GadgetShop"}}}</script>
            """;

        var http = new FakeFetcher()
            .Add("https://www.bol.com/be/nl/s/", search)
            .Add("https://www.bol.com/be/nl/p/logitech-mx-master-3s/", cheapPage)
            .Add("https://www.bol.com/be/nl/p/logitech-mx-keys/", partnerPage);

        var provider = new JsonLdShopProvider(Bol(), http);
        var offers = await provider.SearchAsync(Ctx.For("logitech mx"), CancellationToken.None);

        Assert.Equal(2, offers.Count);
        var own = offers.Single(o => o.Shop == "bol.com");
        Assert.Equal(2.99m, own.ShippingCost);
        Assert.Equal(22.98m, own.Total);
        Assert.Equal(true, own.InStock);

        var partner = offers.Single(o => o.Shop.Contains("GadgetShop"));
        Assert.Equal(0m, partner.ShippingCost);
        Assert.Equal(3, http.Requested.Count);
    }

    [Test]
    public static async Task ShopProviderUsesShippingFromProductPageFirst()
    {
        var http = new FakeFetcher()
            .Add("https://www.bol.com/be/nl/s/", "<a href=\"/be/nl/p/x/9300000000000001/\">x</a>")
            .Add("https://www.bol.com/be/nl/p/x/", ParsingTests.ProductPage);

        var offers = await new JsonLdShopProvider(Bol(), http).SearchAsync(Ctx.For("mx master"), CancellationToken.None);
        Assert.Equal(1, offers.Count);
        Assert.Equal(0m, offers[0].ShippingCost);
        Assert.Equal("From product page", offers[0].ShippingNote);
    }

    [Test]
    public static async Task ShopProviderThrowsWhenEveryProductPageFails()
    {
        var http = new FakeFetcher().Add("https://www.bol.com/be/nl/s/", "<a href=\"/be/nl/p/x/9300000000000001/\">x</a>");
        await Assert.ThrowsAsync<Http.FetchException>(() =>
            new JsonLdShopProvider(Bol(), http).SearchAsync(Ctx.For("x"), CancellationToken.None));
    }

    [Test]
    public static async Task AggregatorListsLowestPriceWhenNoShopOffers()
    {
        var tweakers = ShopCatalog.LoadDefault().Shops.Single(s => s.Id == "tweakers");
        var http = new FakeFetcher()
            .Add("https://tweakers.net/pricewatch/zoeken/", "<a href=\"https://tweakers.net/pricewatch/1851742/logitech-mx-master-3s.html\">")
            .Add("https://tweakers.net/pricewatch/1851742/", """
                <script type="application/ld+json">{"@type":"Product","name":"Logitech MX Master 3S",
                "offers":{"@type":"AggregateOffer","lowPrice":"84.95","priceCurrency":"EUR","offerCount":23}}</script>
                """);

        var offers = await new JsonLdShopProvider(tweakers, http).SearchAsync(Ctx.For("mx master 3s"), CancellationToken.None);
        Assert.Equal(1, offers.Count);
        Assert.Equal("Tweakers Pricewatch (lowest)", offers[0].Shop);
        Assert.Equal(84.95m, offers[0].Price);
        Assert.False(offers[0].ShippingKnown);
    }

    [Test]
    public static async Task AmazonComparesStoresAndAddsShipping()
    {
        var config = new AmazonConfig
        {
            SearchStore = new() { ["BE"] = "amazon.com.be" },
            MaxProducts = 1,
            Stores =
            [
                new AmazonStore { Domain = "amazon.com.be", Shipping = new() { ["BE"] = new ShippingRule { Fee = 2.49m, FreeFrom = 20 } } },
                new AmazonStore { Domain = "amazon.de", Shipping = new() { ["BE"] = new ShippingRule { Fee = 3.49m, FreeFrom = 39 } } },
                new AmazonStore { Domain = "amazon.it", Shipping = new() { ["NL"] = new ShippingRule { Fee = 1m } } },
            ],
        };

        static string Page(string price) =>
            $"<span id=\"productTitle\">Logitech MX Master 3S</span><div id=\"apex_desktop\"><span class=\"a-offscreen\">{price}</span></div>";

        var http = new FakeFetcher()
            .Add("https://www.amazon.com.be/s?k=", "<div data-asin=\"B09HM94VDS\"></div>")
            .Add("https://www.amazon.com.be/dp/B09HM94VDS", Page("€ 99,99"))
            .Add("https://www.amazon.de/dp/B09HM94VDS", Page("35,00 €"));

        var offers = await new AmazonEuProvider(config, http).SearchAsync(Ctx.For("mx master 3s"), CancellationToken.None);

        Assert.Equal(2, offers.Count);
        var de = offers.Single(o => o.Shop == "amazon.de");
        Assert.Equal(3.49m, de.ShippingCost);
        Assert.Equal(38.49m, de.Total);
        Assert.Equal("https://www.hagglezon.com/en/s/B09HM94VDS", de.CompareUrl!.AbsoluteUri);
        Assert.Equal(0m, offers.Single(o => o.Shop == "amazon.com.be").ShippingCost);
        Assert.False(http.Requested.Any(u => u.Host.Contains("amazon.it")));
    }

    [Test]
    public static async Task AmazonBotCheckIsReportedAsBlocked()
    {
        var config = new AmazonConfig
        {
            SearchStore = new() { ["*"] = "amazon.de" },
            Stores = [new AmazonStore { Domain = "amazon.de", Shipping = new() { ["*"] = new ShippingRule() } }],
        };
        var http = new FakeFetcher().Add("https://www.amazon.de/s", "<form action=\"/errors/validateCaptcha\">");
        await Assert.ThrowsAsync<BlockedException>(() =>
            new AmazonEuProvider(config, http).SearchAsync(Ctx.For("x"), CancellationToken.None));

        // Small interstitial without a captcha form ("click to continue shopping").
        var http2 = new FakeFetcher().Add("https://www.amazon.de/s", "<html><body><a href=\"/\">Continue shopping</a></body></html>");
        await Assert.ThrowsAsync<BlockedException>(() =>
            new AmazonEuProvider(config, http2).SearchAsync(Ctx.For("x"), CancellationToken.None));
    }

    [Test]
    public static void RelevanceKeepsMatchesAndDropsAccessories()
    {
        Assert.True(Relevance.Matches("logitech mx master 3s", "Logitech MX Master 3S Performance Wireless Mouse - Graphite"));
        Assert.True(Relevance.Matches("mx master 3s", "Logitech MX-Master 3S"));
        Assert.True(Relevance.Matches("sony wh1000xm5", "Sony WH-1000XM5 zwart"));
        Assert.False(Relevance.Matches("logitech mx master 3s", "Muismat XL zwart"));
        Assert.True(Relevance.Matches("amd ryzen 7 5800x3d", "Ryzen 7 5800X3D, 3,4 GHz (4,5 GHz Turbo Boost) socket AM4 processor"));
        Assert.False(Relevance.Matches("amd ryzen 7 5800x3d", "AMD Ryzen 7 9800X3D"));
        Assert.False(Relevance.Matches("amd ryzen 7 5800x3d", "AMD Ryzen 7 7800X3D"));
        Assert.True(Relevance.Matches("x", ""));
    }

    [Test]
    public static async Task SearchServiceMergesSortsAndReportsEveryProvider()
    {
        var providers = new IOfferProvider[]
        {
            new FakeProvider("a", _ => Task.FromResult<IReadOnlyList<Offer>>(
            [
                Ctx.Offer("Shop A", 90m, 5m, url: "https://a.example/p/1"),
                Ctx.Offer("Shop A", 92m, 5m, url: "https://a.example/p/1?ref=dup"),
                Ctx.Offer("Shop A", 10m, 0m, title: "Muismat XL", url: "https://a.example/p/2"),
            ])),
            new FakeProvider("b", _ => Task.FromResult<IReadOnlyList<Offer>>([Ctx.Offer("Shop B", 93m, 0m, url: "https://b.example/1")])),
            new FakeProvider("c", _ => Task.FromResult<IReadOnlyList<Offer>>([Ctx.Offer("Shop C", 95m, null)])),
            new FakeProvider("broken", _ => throw new InvalidOperationException("boom")),
            new FakeProvider("slow", async ct => { await Task.Delay(TimeSpan.FromSeconds(30), ct); return []; }),
            new FakeProvider("needs-key", _ => Task.FromResult<IReadOnlyList<Offer>>([]), skipReason: "add a key"),
            new FakeProvider("off", _ => throw new InvalidOperationException("should not run")),
        };

        var settings = new AppSettings { TimeoutSeconds = 5, DisabledProviders = ["off"] };
        var reported = new List<ProviderResult>();
        var progress = new SyncProgress<ProviderResult>(reported.Add);

        var outcome = await new PriceSearchService(providers).SearchAsync("logitech mx master 3s", settings, progress);

        Assert.Equal(6, outcome.Providers.Count);
        Assert.Equal(6, reported.Count);
        Assert.Equal(ProviderState.Failed, outcome.Providers.Single(p => p.ProviderId == "broken").State);
        Assert.Equal(ProviderState.TimedOut, outcome.Providers.Single(p => p.ProviderId == "slow").State);
        Assert.Equal(ProviderState.Skipped, outcome.Providers.Single(p => p.ProviderId == "needs-key").State);

        Assert.Equal(3, outcome.Offers.Count);
        Assert.Equal("Shop B", outcome.Offers[0].Shop);   // 93 + 0
        Assert.Equal("Shop A", outcome.Offers[1].Shop);   // 90 + 5, duplicate removed
        Assert.Equal(95m, outcome.Offers[1].Total);
        Assert.Equal("Shop C", outcome.Offers[2].Shop);   // 95 + ?, unknown shipping after known on a tie
    }

    [Test]
    public static async Task SearchServiceHonoursUserCancellation()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var providers = new IOfferProvider[]
        {
            new FakeProvider("slow", async ct => { await Task.Delay(TimeSpan.FromSeconds(30), ct); return []; }),
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new PriceSearchService(providers).SearchAsync("x", new AppSettings { TimeoutSeconds = 30 }, null, cts.Token));
    }

    private sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
    {
        public void Report(T value)
        {
            lock (this)
            {
                action(value);
            }
        }
    }
}
