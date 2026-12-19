namespace PriceCompare.Core.Models;

public sealed record Country(string Code, string Name, string GoogleDomain, string Language, string AcceptLanguage)
{
    public string Display => $"{Name} ({Code})";
}

public static class Countries
{
    public static readonly IReadOnlyList<Country> All =
    [
        new("BE", "België", "google.be", "nl", "nl-BE,nl;q=0.9,fr-BE;q=0.8,en;q=0.7"),
        new("NL", "Nederland", "google.nl", "nl", "nl-NL,nl;q=0.9,en;q=0.8"),
        new("LU", "Luxembourg", "google.lu", "fr", "fr-LU,fr;q=0.9,de;q=0.8,en;q=0.7"),
        new("DE", "Deutschland", "google.de", "de", "de-DE,de;q=0.9,en;q=0.8"),
        new("FR", "France", "google.fr", "fr", "fr-FR,fr;q=0.9,en;q=0.8"),
    ];

    public static Country Default => All[0];

    public static Country Get(string? code) =>
        All.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)) ?? Default;
}
