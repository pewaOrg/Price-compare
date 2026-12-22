namespace PriceCompare.Core.Models;

public enum ProviderState
{
    Ok,
    Failed,
    Skipped,
    TimedOut,
    Cancelled,
}

public sealed record ProviderResult(
    string ProviderId,
    string ProviderName,
    ProviderState State,
    IReadOnlyList<Offer> Offers,
    TimeSpan Elapsed,
    string? Message = null);

public sealed record SearchOutcome(
    string Query,
    Country Country,
    IReadOnlyList<Offer> Offers,
    IReadOnlyList<ProviderResult> Providers,
    int HiddenOutliers = 0);
