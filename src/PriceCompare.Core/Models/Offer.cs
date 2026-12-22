namespace PriceCompare.Core.Models;

/// <summary>One price for one product at one seller.</summary>
public sealed record Offer
{
    /// <summary>Where the offer was found, e.g. "Google Shopping", "Tweakers", "bol.com".</summary>
    public required string Source { get; init; }

    /// <summary>The seller you would actually buy from.</summary>
    public required string Shop { get; init; }

    public required string Title { get; init; }

    public required decimal Price { get; init; }

    /// <summary>Shipping to the selected country. Null means unknown (check at checkout).</summary>
    public decimal? ShippingCost { get; init; }

    public string Currency { get; init; } = "EUR";

    public Uri? Url { get; init; }

    /// <summary>Optional link to a comparison page (e.g. Hagglezon for Amazon products).</summary>
    public Uri? CompareUrl { get; init; }

    public bool? InStock { get; init; }

    /// <summary>Free text about delivery or how the shipping cost was determined.</summary>
    public string? ShippingNote { get; init; }

    /// <summary>Extra text (e.g. the shop's product description) used only to judge relevance, not shown.</summary>
    public string? MatchText { get; init; }

    public decimal Total => Price + (ShippingCost ?? 0m);

    public bool ShippingKnown => ShippingCost.HasValue;
}
