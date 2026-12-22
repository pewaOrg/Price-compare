using System.Globalization;
using System.Text;

namespace PriceCompare.Core.Search;

/// <summary>Drops results that clearly aren't the searched product (accessories, unrelated items).</summary>
public static class Relevance
{
    private const double RequiredShare = 0.6;

    /// <summary>
    /// Title first; some shops use part numbers as titles ("AMD 100-100000651POF"), so the start of
    /// the product description counts too.
    /// </summary>
    public static bool Matches(string query, Models.Offer offer) =>
        Matches(query, offer.Title)
        || (!string.IsNullOrWhiteSpace(offer.MatchText) && Matches(query, offer.MatchText));

    public static bool Matches(string query, string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return true;
        }

        var tokens = Tokenize(query).Where(t => t.Length >= 2).Distinct().ToList();
        if (tokens.Count == 0)
        {
            return true;
        }

        var spaced = " " + string.Join(' ', Tokenize(title)) + " ";
        var compact = spaced.Replace(" ", string.Empty);

        bool Found(string t) => spaced.Contains(t, StringComparison.Ordinal) || compact.Contains(t, StringComparison.Ordinal);

        // Model numbers ("5800x3d", "wh1000xm5", "rtx4070") identify the product: all of them must match,
        // otherwise "Ryzen 7 9800X3D" would pass for a 5800X3D search.
        if (tokens.Where(IsModelToken).Any(t => !Found(t)))
        {
            return false;
        }

        var hits = tokens.Count(Found);
        return hits >= Math.Ceiling(tokens.Count * RequiredShare);
    }

    /// <summary>A token with digits that is long enough to be a model number (not "7" or "3s").</summary>
    internal static bool IsModelToken(string token) => token.Length >= 4 && token.Any(char.IsDigit);

    internal static IEnumerable<string> Tokenize(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }

        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
}
