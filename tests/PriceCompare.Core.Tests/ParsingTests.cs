using PriceCompare.Core.Parsing;
using PriceCompare.Core.Providers;

namespace PriceCompare.Core.Tests;

public static class ParsingTests
{
    public const string ProductPage = """
        <html><head>
        <script type="application/ld+json">{"@context":"https://schema.org","@type":"BreadcrumbList","itemListElement":[]}</script>
        <script type="application/ld+json">
        {
          "@context": "https://schema.org",
          "@type": "Product",
          "name": "Logitech MX Master 3S &amp; Grafiet",
          "offers": {
            "@type": "Offer",
            "price": "89.99",
            "priceCurrency": "EUR",
            "availability": "https://schema.org/InStock",
            "seller": { "@type": "Organization", "name": "bol" },
            "shippingDetails": {
              "@type": "OfferShippingDetails",
              "shippingRate": { "@type": "MonetaryAmount", "value": 0, "currency": "EUR" },
              "shippingDestination": { "@type": "DefinedRegion", "addressCountry": ["BE", "NL"] }
            }
          }
        }
        </script>
        </head><body></body></html>
        """;

    [Test]
    public static void ExtractsProductOfferWithShipping()
    {
        var products = JsonLdExtractor.ExtractProducts(ProductPage);
        Assert.Equal(1, products.Count);

        var p = products[0];
        Assert.Equal("Logitech MX Master 3S & Grafiet", p.Name);
        Assert.Equal(1, p.Offers.Count);
        Assert.Equal(89.99m, p.Offers[0].Price);
        Assert.Equal("EUR", p.Offers[0].Currency);
        Assert.Equal("bol", p.Offers[0].Seller);
        Assert.Equal(true, p.Offers[0].InStock);
        Assert.Equal(2, p.Offers[0].Shipping.Count);
        Assert.True(p.Offers[0].Shipping.All(s => s.Rate == 0m));
    }

    [Test]
    public static void ExtractsGraphAndAggregateOffers()
    {
        const string html = """
            <script type="application/ld+json">
            {"@context":"https://schema.org","@graph":[
              {"@type":"WebPage","name":"x"},
              {"@type":["Product"],"name":"Sony WH-1000XM5",
               "offers":{"@type":"AggregateOffer","lowPrice":279,"highPrice":349,"priceCurrency":"EUR","offerCount":2,
                 "offers":[
                   {"@type":"Offer","price":279,"priceCurrency":"EUR","seller":{"name":"Shop A"},"availability":"http://schema.org/OutOfStock"},
                   {"@type":"Offer","priceSpecification":{"price":"299,00","priceCurrency":"EUR"},"seller":"Shop B"}
                 ]}}
            ]}
            </script>
            """;

        var p = JsonLdExtractor.ExtractProducts(html).Single();
        Assert.Equal("Sony WH-1000XM5", p.Name);
        Assert.Equal(279m, p.LowPrice);
        Assert.Equal(2, p.Offers.Count);
        Assert.Equal(false, p.Offers[0].InStock);
        Assert.Equal(299m, p.Offers[1].Price);
        Assert.Equal("Shop B", p.Offers[1].Seller);
    }

    [Test]
    public static void IgnoresBrokenJsonLd()
    {
        const string html = """
            <script type="application/ld+json">{ this is not json }</script>
            <script type='application/ld+json'>{"@type":"Product","name":"OK","offers":{"price":10,"priceCurrency":"EUR"}}</script>
            """;

        var products = JsonLdExtractor.ExtractProducts(html);
        Assert.Equal(1, products.Count);
        Assert.Equal(10m, products[0].Offers[0].Price);
    }

    [Test]
    public static void ParsesSerpApiShoppingResults()
    {
        const string json = """
            {
              "search_metadata": {"status":"Success"},
              "shopping_results": [
                {"position":1,"title":"Logitech MX Master 3S","source":"Coolblue","price":"€ 99,99","extracted_price":99.99,
                 "product_link":"https://www.google.be/shopping/product/1","delivery":"Gratis levering"},
                {"position":2,"title":"Logitech MX Master 3S","source":"Alternate.be","price":"€ 94,90","extracted_price":94.90,
                 "product_link":"https://www.google.be/shopping/product/2","delivery":"€ 6,99 bezorging"},
                {"position":3,"title":"Logitech MX Master 3S","source":"Some Shop","price":"€ 89,00"},
                {"position":4,"title":"No price","source":"X"}
              ]
            }
            """;

        var offers = SerpApiGoogleShoppingProvider.Parse(json, 40);
        Assert.Equal(3, offers.Count);
        Assert.Equal("Coolblue", offers[0].Shop);
        Assert.Equal(0m, offers[0].ShippingCost);
        Assert.Equal(6.99m, offers[1].ShippingCost);
        Assert.Equal(101.89m, offers[1].Total);
        Assert.Equal(89m, offers[2].Price);
        Assert.Equal((decimal?)null, offers[2].ShippingCost);
    }

    [Test]
    public static async Task SerpApiErrorsSurface()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromResult(SerpApiGoogleShoppingProvider.Parse("""{"error":"Invalid API key."}""", 40)));

        var none = SerpApiGoogleShoppingProvider.Parse("""{"error":"Google hasn't returned any results for this query."}""", 40);
        Assert.Equal(0, none.Count);
    }

    [Test]
    public static void ParsesAmazonProductPage()
    {
        const string html = """
            <span id="productTitle" class="a-size-large">
               Logitech MX Master 3S - Draadloze muis
            </span>
            <div id="corePriceDisplay_desktop_feature_div"><span class="a-price"><span class="a-offscreen">€&nbsp;94,99</span></span></div>
            """;

        var (title, price, inStock) = AmazonEuProvider.ParseProductPage(html);
        Assert.Equal("Logitech MX Master 3S - Draadloze muis", title);
        Assert.Equal(94.99m, price);
        Assert.Equal(true, inStock);

        const string cartHtml = """<input type="hidden" name="items[0.base][customerVisiblePrice][amount]" value="89.50">""";
        Assert.Equal(89.50m, AmazonEuProvider.ParseProductPage(cartHtml).Price);

        Assert.Equal((decimal?)null, AmazonEuProvider.ParseProductPage("<span class=\"a-offscreen\">€ 5,00</span>").Price);
    }

    [Test]
    public static void ExtractsAsinsInOrderWithoutDuplicates()
    {
        const string html = """<div data-asin=""></div><div data-asin="B09HM94VDS"></div><div data-asin="B0B11LJ69K"></div><div data-asin="B09HM94VDS"></div>""";
        var asins = AmazonEuProvider.ExtractAsins(html).ToList();
        Assert.Equal(2, asins.Count);
        Assert.Equal("B09HM94VDS", asins[0]);
    }
}
