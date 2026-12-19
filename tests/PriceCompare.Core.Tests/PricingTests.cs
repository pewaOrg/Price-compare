using PriceCompare.Core.Pricing;

namespace PriceCompare.Core.Tests;

public static class PricingTests
{
    [Test]
    public static void ParsesEuropeanAndUsFormats()
    {
        (string Text, decimal Expected)[] cases =
        [
            ("€ 1.299,99", 1299.99m),
            ("1.299,-", 1299m),
            ("29,99 €", 29.99m),
            ("€29,99", 29.99m),
            ("EUR 29.99", 29.99m),
            ("1,299.99", 1299.99m),
            ("1 299,00 €", 1299.00m),
            ("1\u00A0299,00\u00A0€", 1299.00m),
            ("1299.99", 1299.99m),
            ("129,5", 129.5m),
            ("Prijs: 89,-", 89m),
            ("€ 29,99 voor 3 stuks", 29.99m),
            ("$92.00", 92.00m),
            ("12", 12m),
        ];

        foreach (var (text, expected) in cases)
        {
            Assert.True(PriceParser.TryParse(text, out var value), $"parse '{text}'");
            Assert.Equal(expected, value, $"'{text}'");
        }
    }

    [Test]
    public static void RejectsTextWithoutNumber()
    {
        Assert.False(PriceParser.TryParse("gratis", out _));
        Assert.False(PriceParser.TryParse("", out _));
        Assert.False(PriceParser.TryParse(null, out _));
    }

    [Test]
    public static void ShippingTextHandlesFreeCostAndThresholds()
    {
        Assert.Equal(0m, ShippingText.Parse("Gratis levering", 10m));
        Assert.Equal(0m, ShippingText.Parse("Free delivery", 10m));
        Assert.Equal(0m, ShippingText.Parse("Versandkostenfrei", 10m));
        Assert.Equal(0m, ShippingText.Parse("Livraison gratuite", 10m));
        Assert.Equal(4.95m, ShippingText.Parse("€ 4,95 verzendkosten", 10m));
        Assert.Equal(3.99m, ShippingText.Parse("+€3.99 delivery", 10m));
        Assert.Equal(0m, ShippingText.Parse("Gratis levering vanaf € 50", 79m));
        Assert.Equal((decimal?)null, ShippingText.Parse("Gratis levering vanaf € 50", 20m));
        Assert.Equal((decimal?)null, ShippingText.Parse("Levering morgen", 20m));
        Assert.Equal((decimal?)null, ShippingText.Parse(null, 20m));
    }

    [Test]
    public static void ShippingRuleAppliesThresholdAndMarketplaceSellers()
    {
        var bol = new ShippingRule { Fee = 2.99m, FreeFrom = 25m, FreeIfSellerNot = "bol" };
        Assert.Equal(2.99m, bol.Calculate(19.99m, "bol"));
        Assert.Equal(2.99m, bol.Calculate(19.99m, null));
        Assert.Equal(0m, bol.Calculate(25m, "bol"));
        Assert.Equal(0m, bol.Calculate(9.99m, "GadgetPartner BV"));

        var unknown = new ShippingRule { Fee = null, FreeFrom = 25m };
        Assert.Equal((decimal?)null, unknown.Calculate(10m, null));
        Assert.Equal(0m, unknown.Calculate(30m, null));
    }
}
