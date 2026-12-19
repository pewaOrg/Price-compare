using System.Text.RegularExpressions;

namespace PriceCompare.Core.Pricing;

/// <summary>
/// Turns free-text delivery info ("Gratis levering", "€ 4,95 verzendkosten", "Free delivery over €50")
/// into a shipping cost. Returns null when the cost cannot be determined.
/// </summary>
public static partial class ShippingText
{
    [GeneratedRegex(@"\b(gratis|free|kostenlos|kostenfrei|versandkostenfrei|gratuit|gratuite|offert|offerte|geen\s+(extra\s+)?(verzend|bezorg)kosten)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FreeRx();

    [GeneratedRegex(@"\b(vanaf|boven|from|over|above|ab|dès|des|à\s+partir\s+de|a\s+partir\s+de)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ThresholdRx();

    public static decimal? Parse(string? text, decimal itemPrice)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (FreeRx().IsMatch(text))
        {
            // "Free delivery over €50": only free if the item itself reaches the threshold.
            var threshold = ThresholdRx().Match(text);
            if (threshold.Success && PriceParser.TryParse(text[threshold.Index..], out var minimum))
            {
                return itemPrice >= minimum ? 0m : null;
            }

            return 0m;
        }

        return PriceParser.TryParse(text, out var cost) ? cost : null;
    }
}
