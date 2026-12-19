using PriceCompare.Core.Config;
using PriceCompare.Core.Http;
using PriceCompare.Core.Models;
using PriceCompare.Core.Providers;

namespace PriceCompare.Core.Tests;

/// <summary>Serves canned HTML per URL (matched on URL prefix) so tests never touch the network.</summary>
public sealed class FakeFetcher : IHttpFetcher
{
    private readonly Dictionary<string, string> _pages = new(StringComparer.OrdinalIgnoreCase);

    public List<Uri> Requested { get; } = [];

    public FakeFetcher Add(string urlPrefix, string body)
    {
        _pages[urlPrefix] = body;
        return this;
    }

    public Task<string> GetStringAsync(Uri uri, string acceptLanguage, CancellationToken cancellationToken)
    {
        lock (Requested)
        {
            Requested.Add(uri);
        }

        var match = _pages.Where(p => uri.AbsoluteUri.StartsWith(p.Key, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Key.Length)
            .Select(p => p.Value)
            .FirstOrDefault();

        return match is null ? throw new FetchException(uri, 404) : Task.FromResult(match);
    }
}

public sealed class FakeProvider(string id, Func<CancellationToken, Task<IReadOnlyList<Offer>>> search, string? skipReason = null)
    : IOfferProvider
{
    public string Id => id;

    public string Name => id;

    public string? CannotSearchReason(SearchContext context) => skipReason;

    public Task<IReadOnlyList<Offer>> SearchAsync(SearchContext context, CancellationToken cancellationToken) => search(cancellationToken);
}

public static class Ctx
{
    public static SearchContext For(string query, string country = "BE", AppSettings? settings = null) =>
        new(query, Countries.Get(country), settings ?? new AppSettings { Country = country });

    public static Offer Offer(string shop, decimal price, decimal? shipping, string title = "Logitech MX Master 3S", string? url = null) => new()
    {
        Source = "test",
        Shop = shop,
        Title = title,
        Price = price,
        ShippingCost = shipping,
        Url = url is null ? null : new Uri(url),
    };
}
