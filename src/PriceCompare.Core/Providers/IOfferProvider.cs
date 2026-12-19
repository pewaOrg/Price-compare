using PriceCompare.Core.Config;
using PriceCompare.Core.Models;

namespace PriceCompare.Core.Providers;

public sealed record SearchContext(string Query, Country Country, AppSettings Settings);

public interface IOfferProvider
{
    /// <summary>Stable id used to switch the provider on/off in settings.</summary>
    string Id { get; }

    string Name { get; }

    /// <summary>Returns why this provider can't run for this search (e.g. missing API key), or null if it can.</summary>
    string? CannotSearchReason(SearchContext context);

    Task<IReadOnlyList<Offer>> SearchAsync(SearchContext context, CancellationToken cancellationToken);
}

/// <summary>The site answered with a bot check / CAPTCHA instead of content.</summary>
public sealed class BlockedException(string message) : Exception(message);
