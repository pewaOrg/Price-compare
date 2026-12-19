using System.Globalization;
using System.Text;

namespace PriceCompare.Core.Search;

/// <summary>Drops results that clearly aren't the searched product (accessories, unrelated items).</summary>
public static class Relevance
{
    private const double RequiredShare = 0.6;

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

        var hits = tokens.Count(t => spaced.Contains(t, StringComparison.Ordinal) || compact.Contains(t, StringComparison.Ordinal));
        return hits >= Math.Ceiling(tokens.Count * RequiredShare);
    }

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
