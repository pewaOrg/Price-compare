namespace PriceCompare.Core.Pricing;

/// <summary>
/// A shop's standard shipping policy for one destination country. Configured in shops.json.
/// </summary>
public sealed class ShippingRule
{
    /// <summary>Standard shipping fee. Null = unknown, shown as "?" in the app.</summary>
    public decimal? Fee { get; set; }

    /// <summary>Order value from which shipping is free.</summary>
    public decimal? FreeFrom { get; set; }

    /// <summary>
    /// Marketplace sellers on some shops (e.g. bol.com partners) include shipping in the price.
    /// If set and the offer's seller name does NOT contain this text, shipping is 0.
    /// </summary>
    public string? FreeIfSellerNot { get; set; }

    public string? Note { get; set; }

    public decimal? Calculate(decimal price, string? seller)
    {
        if (!string.IsNullOrWhiteSpace(FreeIfSellerNot)
            && !string.IsNullOrWhiteSpace(seller)
            && !seller.Contains(FreeIfSellerNot, StringComparison.OrdinalIgnoreCase))
        {
            return 0m;
        }

        if (FreeFrom is { } threshold && price >= threshold)
        {
            return 0m;
        }

        return Fee;
    }
}
