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
        Assert.True(catalog.CatalogVersion >= 2);
        Assert.False(catalog.Shops.Single(s => s.Id == "tweakers").Enabled);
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
    public static void AmazonSkipsAdsBannersAndAccessories()
    {
        static string Block(string asin, string title, bool ad = false) =>
            $"<div role=\"listitem\" data-asin=\"{asin}\" data-index=\"3\" data-component-type=\"s-search-result\" class=\"s-result-item{(ad ? " AdHolder" : "")}\">"
            + $"<img class=\"s-image\" alt=\"{(ad ? "Gesponsorde advertentie - " : "")}{title}\"><h2 aria-label=\"{(ad ? "Gesponsorde advertentie - " : "")}{title}\"><span>{title}</span></h2></div>";

        var html = "<div data-asin=\"B0DXZST2JG\" class=\"banner\"></div>"     // brand banner (a Dyson)
                   + Block("B0DTPDTR73", "Miele Triflex HX1 Cat &amp; Dog steelstofzuiger", ad: true)
                   + Block("B0CQLTRPD6", "KFD Voeding 30 V oplader oplaadkabel voor Miele Triflex stofzuiger HX1/HX2 Cat&amp;Dog")
                   + Block("B0C6H9MJ2F", "Reservefilter voor stofzuiger, fijnstoffilter, Miele TriFlex HX1 FSF Pro Cat Dog")
                   + Block("B0B5TRIFLX", "Miele Triflex HX1 Cat &amp; Dog draadloze steelstofzuiger")
                   + Block("B0DUOFLEX1", "Miele Duoflex HX1 Cat &amp; Dog 3-in-1");

        var results = AmazonEuProvider.ExtractResults(html);
        Assert.Equal(5, results.Count);
        Assert.True(results[0].Sponsored);
        Assert.Equal("Miele Triflex HX1 Cat & Dog steelstofzuiger", results[0].Title);

        var picked = AmazonEuProvider.PickAsins(html, Ctx.For("miele stofzuiger cat and dog hx1")).ToList();
        Assert.Equal(2, picked.Count);
        Assert.Equal("B0B5TRIFLX", picked[0]);
        Assert.Equal("B0DUOFLEX1", picked[1]);
    }

    [Test]
    public static void ProductLinksForAccessoriesAreSkipped()
    {
        var links = new[]
        {
            "https://www.bol.com/be/nl/p/kleanburg-filter-geschikt-voor-miele-duoflex-hx1-steelstofzuiger/9300000100000001/",
            "https://www.bol.com/be/nl/p/compatibele-oplader-voor-de-miele-triflex-hx1/9300000100000002/",
            "https://www.bol.com/be/nl/p/borstelrol/9300000100000003/",
            "https://www.bol.com/be/nl/p/miele-triflex-hx1-cat-dog-steelstofzuiger/9300000100000004/",
        }.Select(u => new Uri(u));

        var ranked = JsonLdShopProvider.RankLinks(links, Ctx.For("miele stofzuiger cat and dog hx1"), 3);
        Assert.Equal(2, ranked.Count);
        Assert.True(ranked[0].AbsolutePath.Contains("miele-triflex-hx1-cat-dog"));
        Assert.True(ranked[1].AbsolutePath.Contains("borstelrol"));
    }

    [Test]
    public static void PartNumberLinkKeepsASlotNextToNameMatches()
    {
        // MediaMarkt's 5800X3D search: the CPU itself is listed by part number, between gaming PCs.
        var links = new[]
        {
            "/nl/product/_sedatech-amd-ryzen-7-5800x3d-watercooling-amd-ryzen-7-5800x3d-8x-38ghz-max-45ghz-16-gb-geforce-rtxtm-5070-185822689.html",
            "/nl/product/_amd-100-100000651pof-processor-179564674.html",
            "/nl/product/_sedatech-amd-ryzen-7-5800x3d-watercooling-amd-ryzen-7-5800x3d-8x-38ghz-max-45ghz-32-gb-geforce-rtxtm-5060-ti-185825227.html",
            "/nl/product/_amd-6695-7800x3d-processor-104887081.html",
        }.Select(u => new Uri(new Uri("https://www.mediamarkt.be"), u));

        var ranked = JsonLdShopProvider.RankLinks(links, Ctx.For("5800X3D"), 3);
        Assert.Equal(3, ranked.Count);
        Assert.True(ranked.Any(u => u.AbsolutePath.Contains("100-100000651pof")));
        Assert.Equal(1, ranked.Count(u => u.AbsolutePath.Contains("sedatech")));   // near-duplicates count once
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
    public static async Task PicksTheVariantThePageIsAbout()
    {
        // bol.com: a ProductGroup with several variants; the page URL carries the variant's id.
        const string page = """
            <script type="application/ld+json">{"@type":"ProductGroup","name":"AMD Ryzen Boxed","hasVariant":[
              {"@type":"Product","@id":"https://www.bol.com/#9300000013764932","productID":"9300000013764932","name":"AMD Ryzen 5 5600X Boxed",
               "offers":{"@type":"Offer","price":"154.01","priceCurrency":"EUR","seller":{"name":"NBB.com"}}},
              {"@type":"Product","@id":"https://www.bol.com/#9300000145270342","productID":"9300000145270342","name":"AMD Ryzen 7 7800X3D Boxed",
               "offers":{"@type":"Offer","price":"320.48","priceCurrency":"EUR","seller":{"name":"bol"}}}
            ]}</script>
            """;

        var http = new FakeFetcher()
            .Add("https://www.bol.com/be/nl/s/", "<a href=\"/be/nl/p/amd-ryzen-7-7800x3d/9300000145270342/\">x</a>")
            .Add("https://www.bol.com/be/nl/p/amd-ryzen-7-7800x3d/", page);

        var offers = await new JsonLdShopProvider(Bol(), http).SearchAsync(Ctx.For("7800x3d"), CancellationToken.None);
        Assert.Equal(1, offers.Count);
        Assert.Equal("AMD Ryzen 7 7800X3D Boxed", offers[0].Title);
        Assert.Equal(320.48m, offers[0].Price);
    }

    [Test]
    public static void ReadsProductNestedInBuyAction()
    {
        // MediaMarkt wraps the product in a BuyAction, sold by a marketplace seller with free shipping to BE.
        const string page = """
            <script type="application/ld+json">{"@context":"https://schema.org/","@type":"BuyAction","object":{"@type":"Product",
              "name":"AMD 100-100000651POF Processor","sku":"179564674",
              "offers":[{"@type":"Offer","price":408.48,"priceCurrency":"EUR","availability":"https://schema.org/InStock",
                "seller":{"@type":"Organization","name":"Gpasplus BE"},
                "shippingDetails":{"@type":"OfferShippingDetails","shippingDestination":{"@type":"DefinedRegion","addressCountry":{"@type":"Country","name":"BE"}},
                  "shippingRate":{"@type":"MonetaryAmount","value":0,"currency":"EUR"}}}]}}</script>
            """;

        var product = Parsing.JsonLdExtractor.ExtractProducts(page).Single();
        Assert.Equal(408.48m, product.Offers[0].Price);
        Assert.Equal("BE", product.Offers[0].Shipping[0].Country);
        Assert.Equal(0m, product.Offers[0].Shipping[0].Rate);
        Assert.True(product.BelongsTo(new Uri("https://www.mediamarkt.be/nl/product/_amd-100-100000651pof-processor-179564674.html")));
    }

    [Test]
    public static async Task PartNumberTitleIsKeptWhenDescriptionNamesTheModel()
    {
        const string page = """
            <script type="application/ld+json">{"@type":"Product","productID":"9300000323565374","name":"AMD - 100-100000651POF - Processor",
              "description":"<p>De AMD Ryzen&trade; 7 5800X3D is de ultieme gamingprocessor op elk DDR4-platform.</p>",
              "offers":{"@type":"Offer","price":"395.00","priceCurrency":"EUR","availability":"InStock","seller":{"name":"Azerty.nl BE"}}}</script>
            """;

        var http = new FakeFetcher()
            .Add("https://www.bol.com/be/nl/s/", "<a href=\"/be/nl/p/amd-ryzen-7-5800x3d/9300000323565374/\">x</a>")
            .Add("https://www.bol.com/be/nl/p/amd-ryzen-7-5800x3d/", page);

        var providers = new IOfferProvider[] { new JsonLdShopProvider(Bol(), http) };
        var outcome = await new PriceSearchService(providers).SearchAsync("5800X3D", new AppSettings());

        Assert.Equal(1, outcome.Offers.Count);
        Assert.Equal("bol.com (Azerty.nl BE)", outcome.Offers[0].Shop);
        Assert.Equal(0m, outcome.Offers[0].ShippingCost);   // partner seller: shipping included
    }

    [Test]
    public static async Task IdealoPricesComeFromTheSearchPage()
    {
        static string Tile(string id, string title, string price) => $$"""
            <div data-testid="unit-product-summary" class="relative"><div class="flex w-full" data-testid="resultItemLink"><a href="https://www.idealo.de/preisvergleich/OffersOfProduct/{{id}}" class="block w-full" data-testid="link"><div data-testid="product-summary-title" class="line-clamp-3">{{title}}</div></a></div>
            <div class="pb-2.5"><p><span>8 Kern Prozessor, Sockel AM4</span></p></div></div>
            <div data-testid="product-rating"><span>Note &#8709; 3,5</span></div>
            <div class="mt-auto"><div data-testid="detailed-price-info" data-view-mode="grid"><div class="text-xs">26 Angebote</div><div data-testid="detailed-price-info-price" class="flex"><span class="text-xl">ab</span><span>{{price}}</span></div></div></div>
            """;

        var html = Tile("202115887_-ryzen-7-5800x3d-amd.html", "AMD Ryzen 7 5800X3D", "344,98 €")
                   + Tile("211370656_-ryzen-7-5800x3d-10th.html", "AMD Ryzen 7 5800X3D 10th Anniversary Edition", "1.165,62 €");

        var idealo = ShopCatalog.LoadDefault().Shops.Single(s => s.Id == "idealo-de");
        var http = new FakeFetcher().Add("https://www.idealo.de/preisvergleich/MainSearchProductCategory.html", html);

        var offers = await new JsonLdShopProvider(idealo, http).SearchAsync(Ctx.For("5800X3D"), CancellationToken.None);

        Assert.Equal(2, offers.Count);
        Assert.Equal("AMD Ryzen 7 5800X3D", offers[0].Title);
        Assert.Equal(344.98m, offers[0].Price);
        Assert.Equal(1165.62m, offers[1].Price);
        Assert.Equal("idealo.de (lowest)", offers[0].Shop);
        Assert.False(offers[0].ShippingKnown);
        Assert.Equal("https://www.idealo.de/preisvergleich/OffersOfProduct/202115887_-ryzen-7-5800x3d-amd.html", offers[0].Url!.AbsoluteUri);
        Assert.Equal(1, http.Requested.Count);   // no product pages opened
    }

    [Test]
    public static async Task MatchTextPatternRescuesPartNumberTitles()
    {
        var shop = new ShopDefinition
        {
            Id = "mm", Name = "MediaMarkt",
            SearchUrls = new() { ["BE"] = "https://www.mediamarkt.be/nl/search.html?query={query}" },
            ProductLinkPattern = "href=\"(/nl/product/[^\"]+\\.html)\"",
            MatchTextPattern = "data-test=\"pdp-description-pim-fallback\"[^>]*>([^<]{1,600})",
            Shipping = new() { ["BE"] = new ShippingRule { Fee = null } },
        };

        const string page = """
            <script type="application/ld+json">{"@type":"BuyAction","object":{"@type":"Product","name":"AMD 100-100000651POF Processor",
              "description":"Bestel de AMD 100-100000651POF Processor nu bij MediaMarkt.",
              "offers":[{"@type":"Offer","price":408.48,"priceCurrency":"EUR","seller":{"name":"Gpasplus BE"}}]}}</script>
            <div data-test="pdp-description-pim-fallback" class="x">AMD Ryzen 7 5800X3D 10th Anniversary Edition Box AM4</div>
            """;

        var http = new FakeFetcher()
            .Add("https://www.mediamarkt.be/nl/search.html", "<a href=\"/nl/product/_amd-100-100000651pof-processor-179564674.html\">x</a>")
            .Add("https://www.mediamarkt.be/nl/product/", page);

        var outcome = await new PriceSearchService([new JsonLdShopProvider(shop, http)]).SearchAsync("5800X3D", new AppSettings());
        Assert.Equal(1, outcome.Offers.Count);
        Assert.Equal(408.48m, outcome.Offers[0].Price);
        Assert.Equal("AMD 100-100000651POF Processor", outcome.Offers[0].Title);
    }

    [Test]
    public static async Task CompleteSystemsAreHiddenAsPriceOutliers()
    {
        Offer O(string shop, decimal price) => Ctx.Offer(shop, price, 0m, title: "Ryzen 7 5800X3D", url: $"https://{shop}.example/{price}");
        var offers = new[] { O("a", 344.98m), O("b", 353m), O("c", 359m), O("d", 395m), O("e", 408.48m), O("f", 1499m), O("g", 2199.90m), O("h", 3609m) };

        var service = new PriceSearchService([new FakeProvider("p", _ => Task.FromResult<IReadOnlyList<Offer>>(offers))]);
        var outcome = await service.SearchAsync("5800X3D", new AppSettings());
        Assert.Equal(5, outcome.Offers.Count);
        Assert.Equal(3, outcome.HiddenOutliers);

        var all = await service.SearchAsync("5800X3D", new AppSettings { HidePriceOutliers = false });
        Assert.Equal(8, all.Offers.Count);

        // Too few offers to judge: nothing is hidden.
        Assert.Equal(3, PriceSearchService.WithoutPriceOutliers([O("a", 10m), O("b", 11m), O("c", 500m)]).Count);
    }

    [Test]
    public static void AccessoriesForTheProductAreRecognised()
    {
        const string q = "miele stofzuiger cat and dog hx1";
        Assert.True(Relevance.LooksLikeAccessory(q, "SQOON® HEPA-Filter – Geschikt voor Miele Triflex HX1 FSF Pro Cat & Dog"));
        Assert.True(Relevance.LooksLikeAccessory(q, "Compatibele Oplader voor de Miele Triflex HX1, Triflex HX2 en Duoflex"));
        Assert.True(Relevance.LooksLikeAccessory(q, "Ersatzfilter kompatibel mit Miele Triflex HX1"));
        Assert.False(Relevance.LooksLikeAccessory(q, "Miele Triflex HX1 Cat & Dog - Steelstofzuiger, geschikt voor huisdieren"));
        Assert.False(Relevance.LooksLikeAccessory("logitech mx master 3s", "Logitech MX Master 3S souris sans fil, compatible avec Windows et macOS"));
        Assert.False(Relevance.LooksLikeAccessory("miele hx1 filter compatibel", "HEPA filter compatibel met Miele HX1"));   // asked for it
        Assert.True(Relevance.LooksLikeAccessory(q, "vhbw filter für Miele Complete C3 Cat and Dog Powerline"));
        Assert.True(Relevance.LooksLikeAccessory(q, "INF Rolborstel voor Miele Triflex HX1 Pro/Triflex HX1 Cat & Dog"));
        Assert.True(Relevance.LooksLikeAccessory(q, "Reservefilter voor stofzuiger, fijnstoffilter, Miele TriFlex HX1 FSF Pro Cat Dog"));
        Assert.False(Relevance.LooksLikeAccessory("iphone 15 hoesje", "Spigen hoesje voor iPhone 15 transparant"));
        Assert.False(Relevance.LooksLikeAccessory("5800x3d", "Ryzen 7 5800X3D Desktop Processor voor AM4 Socket en DDR4"));

        Assert.True(Relevance.LooksLikeAccessory(q, "Miele stofzuigeraccessoireset voor Triflex HX1 Cat & Dog - 1 rolborstel, 2 filters"));
        Assert.True(Relevance.LooksLikeAccessory(q, "HX1 Vervangende fijnstoffilter voor Miele TriFlex HX1 FSF Pro draadloze stofzuiger"));
        Assert.False(Relevance.LooksLikeAccessory("dyson v8", "Dyson V8 Advanced steelstofzuiger with 2 accessories"));
        Assert.False(Relevance.LooksLikeAccessory("miele hx1", "Miele Triflex HX1 energiesparender Akku-Staubsauger inkl. Zubehör"));
        Assert.False(Relevance.LooksLikeAccessory(q, "Miele Triflex HX1 Cat & Dog, perfect for cat & dog hair"));

        // "hx1" is a model number now: other Miele Cat & Dog models don't count as a match.
        Assert.False(Relevance.Matches(q, "Miele CX1 Cat& Dog SNRF0"));
        Assert.True(Relevance.Matches(q, "Miele Duoflex HX1 Cat & Dog"));

        // "and" no longer counts as a search word that must appear.
        Assert.True(Relevance.Matches(q, "Miele Triflex HX1 Cat & Dog"));
    }

    [Test]
    public static async Task AccessoriesDontDragTheTypicalPriceDown()
    {
        Offer O(string title, decimal price) => Ctx.Offer("s" + price, price, 0m, title: title, url: $"https://x.example/{price}");
        var offers = new[]
        {
            O("SQOON HEPA-Filter Geschikt voor Miele Triflex HX1 Cat & Dog", 19.43m),
            O("Compatibele Oplader voor de Miele Triflex HX1", 45m),
            O("Miele Triflex HX1 Cat & Dog steelstofzuiger", 549m),
            O("Miele Triflex HX1 Cat&Dog", 579m),
            O("Miele Triflex HX1 Cat & Dog Obsidian Black", 599m),
            O("Miele Triflex HX1 Cat & Dog stofzuiger", 629m),
        };

        var service = new PriceSearchService([new FakeProvider("p", _ => Task.FromResult<IReadOnlyList<Offer>>(offers))]);
        var outcome = await service.SearchAsync("miele stofzuiger cat and dog hx1", new AppSettings());

        Assert.Equal(4, outcome.Offers.Count);
        Assert.Equal(0, outcome.HiddenOutliers);
        Assert.Equal(549m, outcome.Offers[0].Price);
        Assert.Equal("1 unrelated hidden, 1 accessories hidden", outcome.Providers[0].Message);
    }

    [Test]
    public static async Task SearchResultPatternNeedsNamedGroups()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Task.FromResult(
            ShopCatalog.Parse("""{"shops":[{"id":"x","name":"X","searchResultPattern":"<a href=\"([^\"]+)\">"}]}""")));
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
