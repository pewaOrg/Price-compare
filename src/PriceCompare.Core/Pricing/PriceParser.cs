using System.Globalization;
using System.Text.RegularExpressions;

namespace PriceCompare.Core.Pricing;

/// <summary>
/// Parses prices as shops write them: "€ 1.299,99", "1.299,-", "29,99 €", "EUR 29.99", "1,299.99", "1 299,00".
/// </summary>
public static partial class PriceParser
{
    // Digits, optional thousand groups, optional 1-2 digit decimal part, not followed by another digit.
    [GeneratedRegex(@"\d+(?:[\s\u00A0\u202F.,']\d{3})*(?:[.,]\d{1,2})?(?!\d)")]
    private static partial Regex NumberRx();

    [GeneratedRegex(@"[\s\u00A0\u202F']")]
    private static partial Regex GroupSpaceRx();

    public static bool TryParse(string? text, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var match = NumberRx().Match(text);
        if (!match.Success)
        {
            return false;
        }

        var raw = GroupSpaceRx().Replace(match.Value, string.Empty);
        var lastSep = raw.LastIndexOfAny(['.', ',']);

        string normalized;
        if (lastSep >= 0 && raw.Length - lastSep - 1 is 1 or 2)
        {
            var integerPart = raw[..lastSep].Replace(".", string.Empty).Replace(",", string.Empty);
            normalized = integerPart + "." + raw[(lastSep + 1)..];
        }
        else
        {
            normalized = raw.Replace(".", string.Empty).Replace(",", string.Empty);
        }

        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    public static decimal? ParseOrNull(string? text) => TryParse(text, out var v) ? v : null;
}
