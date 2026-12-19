using System.Text.Json;
using PriceCompare.Core.Http;
using PriceCompare.Core.Models;
using PriceCompare.Core.Pricing;

namespace PriceCompare.Core.Providers;

/// <summary>
/// Google Shopping results through SerpApi (https://serpapi.com/google-shopping-api).
/// Broadest coverage of shops; needs an API key (free tier available).
/// </summary>
public sealed class SerpApiGoogleShoppingProvider(IHttpFetcher http) : IOfferProvider
{
    public const string ProviderId = "google-shopping";

    public string Id => ProviderId;

    public string Name => "Google Shopping";

    public string? CannotSearchReason(SearchContext context) =>
        string.IsNullOrWhiteSpace(context.Settings.SerpApiKey) ? "add a SerpApi key in Settings" : null;

    public async Task<IReadOnlyList<Offer>> SearchAsync(SearchContext context, CancellationToken cancellationToken)
    {
        var c = context.Country;
        var url = "https://serpapi.com/search.json?engine=google_shopping"
                  + "&q=" + Uri.EscapeDataString(context.Query)
                  + "&gl=" + c.Code.ToLowerInvariant()
                  + "&hl=" + c.Language
                  + "&google_domain=" + c.GoogleDomain
                  + "&api_key=" + Uri.EscapeDataString(context.Settings.SerpApiKey!);

        string json;
        try
        {
            json = await http.GetStringAsync(new Uri(url), c.AcceptLanguage, cancellationToken).ConfigureAwait(false);
        }
        catch (FetchException ex) when (ex.StatusCode is 401 or 403)
        {
            throw new InvalidOperationException("SerpApi rejected the API key. Check it in Settings.");
        }
        catch (FetchException ex) when (ex.StatusCode == 429)
        {
            throw new InvalidOperationException("SerpApi search quota used up for this period.");
        }

        return Parse(json, maxResults: 40);
    }

    internal static IReadOnlyList<Offer> Parse(string json, int maxResults)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("error", out var error))
        {
            var message = error.GetString() ?? "Unknown SerpApi error";
            if (message.Contains("hasn't returned any results", StringComparison.OrdinalIgnoreCase))
            {
                return [];
            }

            throw new InvalidOperationException(message);
        }

        if (!root.TryGetProperty("shopping_results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var offers = new List<Offer>();
        foreach (var item in results.EnumerateArray().Take(maxResults))
        {
            var price = ReadPrice(item);
            if (price is not > 0)
            {
                continue;
            }

            var delivery = Str(item, "delivery");
            var link = Str(item, "product_link") ?? Str(item, "link");

            offers.Add(new Offer
            {
                Source = "Google Shopping",
                Shop = Str(item, "source") ?? "Unknown shop",
                Title = Str(item, "title") ?? string.Empty,
                Price = price.Value,
                ShippingCost = ShippingText.Parse(delivery, price.Value),
                ShippingNote = delivery,
                Url = Uri.TryCreate(link, UriKind.Absolute, out var uri) ? uri : null,
            });
        }

        return offers;
    }

    private static decimal? ReadPrice(JsonElement item)
    {
        if (item.TryGetProperty("extracted_price", out var extracted) && extracted.ValueKind == JsonValueKind.Number
            && extracted.TryGetDecimal(out var value))
        {
            return value;
        }

        return PriceParser.ParseOrNull(Str(item, "price"));
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
