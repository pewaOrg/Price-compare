using System.Globalization;
using System.Text;

namespace PriceCompare.Core.Search;

/// <summary>Drops results that clearly aren't the searched product (accessories, unrelated items).</summary>
public static class Relevance
{
    private const double RequiredShare = 0.6;

    // Filler words that say nothing about the product ("cat and dog", "kat en hond").
    private static readonly HashSet<string> StopWords =
    [
        "and", "en", "et", "und", "of", "the", "de", "het", "een", "le", "la", "les", "des", "du",
        "der", "die", "das", "with", "met", "mit", "avec", "voor", "for", "pour", "fur",
    ];

    // Word-prefix sequences that mark a third-party accessory or spare part made to fit something
    // ("HEPA filter, geschikt voor Miele", "compatibele oplader voor ..."). Matched on accent-free tokens.
    private static readonly string[][] AccessoryMarkers =
    [
        ["geschikt", "voor"], ["passend", "voor"], ["passend", "fur"], ["geeignet", "fur"], ["suitable", "for"],
        ["replacement", "for"], ["adapte", "pour"], ["convient", "pour"], ["accessoire", "voor"], ["accessory", "for"],
        ["compatib"], ["kompatib"], ["vervang"], ["ersatz"], ["spare", "part"],
    ];

    // How many words after the marker may name the product ("oplader voor de Miele" = 3).
    private const int AccessoryWindow = 6;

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

        var tokens = Tokenize(query).Where(t => t.Length >= 2 && !StopWords.Contains(t)).Distinct().ToList();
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

    // "filter für Miele", "oplader voor Miele": a preposition right before a search word.
    private static readonly HashSet<string> Prepositions = ["voor", "for", "fur", "pour", "per", "para"];

    // Words (or parts of compound words) that name accessories: "stofzuigeraccessoireset", "Zubehör".
    private static readonly string[] AccessoryNouns = ["accessoire", "accessor", "zubehor", "toebehor", "ersatzteil", "reserveonderde"];

    // "Dyson V8 with 2 accessories" is the product itself.
    private static readonly HashSet<string> IncludingWords = ["met", "with", "mit", "avec", "incl", "inclusief", "including", "inkl", "plus", "en", "and"];

    /// <summary>
    /// True when the title reads like an accessory or spare part FOR the searched product:
    /// <list type="bullet">
    /// <item>a marker ("geschikt voor", "compatible", "vervangende") or preposition ("für", "voor") followed
    /// shortly by a search word, unless the title already named something else from the search before it
    /// ("Spigen hoesje voor iPhone 15" is kept when you search for an iPhone 15 hoesje);</item>
    /// <item>or an accessory noun ("accessoireset", "Zubehör") that isn't preceded by "met"/"with".</item>
    /// </list>
    /// Searches that ask for accessories themselves ("filter compatibel ...") skip the check.
    /// </summary>
    public static bool LooksLikeAccessory(string query, string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        var queryTokens = Tokenize(query).Where(t => t.Length >= 2 && !StopWords.Contains(t)).ToHashSet();
        var words = Tokenize(title).ToArray();

        if (AccessoryMarkers.Any(marker => queryTokens.Any(q => q.StartsWith(marker[0], StringComparison.Ordinal)))
            || AccessoryNouns.Any(noun => queryTokens.Any(q => q.Contains(noun, StringComparison.Ordinal))))
        {
            return false;
        }

        for (var i = 0; i < words.Length; i++)
        {
            if ((AccessoryNouns.Any(noun => words[i].Contains(noun, StringComparison.Ordinal)) || words[i] is "spare" or "spares")
                && !words.Skip(Math.Max(0, i - 3)).Take(Math.Min(i, 3)).Any(IncludingWords.Contains))
            {
                return true;
            }

            var markerLength = Prepositions.Contains(words[i]) ? 1 : MarkerLengthAt(words, i);
            if (markerLength == 0)
            {
                continue;
            }

            var window = Prepositions.Contains(words[i]) ? 3 : AccessoryWindow;
            var after = words.Skip(i + markerLength).Take(window).ToList();
            if (!after.Any(queryTokens.Contains))
            {
                continue;
            }

            // Search words named before the marker that don't come back after it describe the item itself.
            var allAfter = words.Skip(i + markerLength).ToHashSet();
            var ownWords = words.Take(i).Where(queryTokens.Contains).Where(w => !allAfter.Contains(w));
            if (!ownWords.Any())
            {
                return true;
            }
        }

        return false;
    }

    private static int MarkerLengthAt(string[] words, int i)
    {
        foreach (var marker in AccessoryMarkers)
        {
            if (i + marker.Length <= words.Length
                && marker.Select((part, k) => words[i + k].StartsWith(part, StringComparison.Ordinal)).All(x => x))
            {
                return marker.Length;
            }
        }

        return 0;
    }

    /// <summary>
    /// A token that looks like a model number: letters and digits mixed ("hx1", "a55", "5800x3d") or a
    /// longer number ("5800"). Not "7", "15" or "3s".
    /// </summary>
    internal static bool IsModelToken(string token) =>
        (token.Length >= 3 && token.Any(char.IsDigit) && token.Any(char.IsLetter))
        || (token.Length >= 4 && token.Any(char.IsDigit));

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
