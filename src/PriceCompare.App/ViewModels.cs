using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using PriceCompare.Core.Models;

namespace PriceCompare.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One row in the results grid.</summary>
public sealed class OfferRow(Offer offer) : Observable
{
    private static readonly CultureInfo Money = CultureInfo.GetCultureInfo("nl-BE");

    private bool _isBest;

    public Offer Offer { get; } = offer;

    public string Shop => Offer.Shop;

    public string Title => Offer.Title;

    public string Source => Offer.Source;

    public decimal Price => Offer.Price;

    public decimal Total => Offer.Total;

    /// <summary>Sort key: unknown shipping sorts after every known cost.</summary>
    public decimal ShippingSort => Offer.ShippingCost ?? decimal.MaxValue;

    public string PriceText => Format(Offer.Price);

    public string ShippingText => Offer.ShippingCost switch
    {
        null => "?",
        0m => "Free",
        var cost => Format(cost.Value),
    };

    public string TotalText => Offer.ShippingKnown ? Format(Offer.Total) : Format(Offer.Total) + " + ?";

    public string StockText => Offer.InStock switch
    {
        true => "In stock",
        false => "Out of stock",
        null => "",
    };

    public string ShippingTooltip => Offer.ShippingNote ?? (Offer.ShippingKnown ? "" : "Shipping cost unknown, check at checkout");

    public Uri? Url => Offer.Url;

    public Uri? CompareUrl => Offer.CompareUrl;

    public bool HasCompareUrl => Offer.CompareUrl is not null;

    public bool IsBest
    {
        get => _isBest;
        set => Set(ref _isBest, value);
    }

    private string Format(decimal amount) =>
        string.Equals(Offer.Currency, "EUR", StringComparison.OrdinalIgnoreCase)
            ? amount.ToString("C", Money)
            : $"{amount:0.00} {Offer.Currency}";
}

/// <summary>Status chip per source below the results.</summary>
public sealed class ProviderStatusRow(string id, string name) : Observable
{
    private string _state = "Searching...";
    private string _kind = "Busy";
    private string? _detail;

    public string Id { get; } = id;

    public string Name { get; } = name;

    public string State
    {
        get => _state;
        private set
        {
            Set(ref _state, value);
            Raise(nameof(Display));
        }
    }

    /// <summary>Busy, Ok, Empty, Warning, Error, Skipped (drives the chip colour).</summary>
    public string Kind
    {
        get => _kind;
        private set => Set(ref _kind, value);
    }

    public string? Detail
    {
        get => _detail;
        private set => Set(ref _detail, value);
    }

    public string Display => $"{Name}: {State}";

    public void Apply(ProviderResult result)
    {
        var seconds = $"{result.Elapsed.TotalSeconds:0.0}s";
        (State, Kind) = result.State switch
        {
            ProviderState.Ok when result.Offers.Count > 0 => ($"{result.Offers.Count} offer(s), {seconds}", "Ok"),
            ProviderState.Ok when result.Message is not null => ($"nothing matching ({result.Message}), {seconds}", "Empty"),
            ProviderState.Ok => ($"nothing found, {seconds}", "Empty"),
            ProviderState.Skipped => ($"skipped ({result.Message})", "Skipped"),
            ProviderState.TimedOut => ("timed out", "Warning"),
            ProviderState.Cancelled => ("cancelled", "Skipped"),
            _ => ("failed", "Error"),
        };
        Detail = result.Message;
    }
}

/// <summary>Checkbox per source in Settings.</summary>
public sealed class ProviderToggle(string id, string name, bool enabled) : Observable
{
    private bool _enabled = enabled;

    public string Id { get; } = id;

    public string Name { get; } = name;

    public bool Enabled
    {
        get => _enabled;
        set => Set(ref _enabled, value);
    }
}
