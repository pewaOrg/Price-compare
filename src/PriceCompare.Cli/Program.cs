using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PriceCompare.Core.Config;
using PriceCompare.Core.Http;
using PriceCompare.Core.Models;
using PriceCompare.Core.Providers;
using PriceCompare.Core.Search;

namespace PriceCompare.Cli;

/// <summary>
/// Usage: pricecompare-cli --query "AMD Ryzen 7 5800X3D" [--country BE] [--dump folder] [--all]
/// SERPAPI_KEY environment variable enables Google Shopping.
/// --dump saves every downloaded page plus a request log, to debug shop patterns.
/// --all shows results the relevance filter would hide.
/// --replay folder re-runs the search against a saved --dump instead of the live sites (offline debugging).
/// </summary>
public static class Program
{
    private static readonly CultureInfo Money = CultureInfo.GetCultureInfo("nl-BE");

    public static async Task<int> Main(string[] args)
    {
        var query = Arg(args, "--query");
        if (string.IsNullOrWhiteSpace(query))
        {
            Console.Error.WriteLine("Usage: pricecompare-cli --query \"product\" [--country BE] [--dump folder] [--all]");
            return 2;
        }

        var settings = new AppSettings
        {
            Country = Arg(args, "--country") ?? "BE",
            SerpApiKey = Environment.GetEnvironmentVariable("SERPAPI_KEY"),
            HideUnrelatedResults = !args.Contains("--all"),
            HidePriceOutliers = !args.Contains("--all"),
            HideAccessories = !args.Contains("--all"),
            TimeoutSeconds = 45,
        };

        var dump = Arg(args, "--dump");
        var replay = Arg(args, "--replay");
        using var http = new HttpFetcher();
        IHttpFetcher inner = replay is null ? http : ReplayFetcher.Load(replay);
        var fetcher = new RecordingFetcher(inner, dump);

        var service = new PriceSearchService(ProviderFactory.CreateAll(ShopCatalog.LoadDefault(), fetcher));
        var country = Countries.Get(settings.Country);
        Console.WriteLine($"Searching \"{query}\", delivery to {country.Name} ({country.Code})");
        Console.WriteLine();

        var sw = Stopwatch.StartNew();
        var outcome = await service.SearchAsync(query, settings);
        sw.Stop();

        var report = BuildReport(outcome, sw.Elapsed, fetcher.Log);
        Console.WriteLine(report);

        if (dump is not null)
        {
            Directory.CreateDirectory(dump);
            await File.WriteAllTextAsync(Path.Combine(dump, "report.md"), report);
            await File.WriteAllTextAsync(Path.Combine(dump, "requests.log"), string.Join(Environment.NewLine, fetcher.Log));
            await File.WriteAllTextAsync(Path.Combine(dump, "results.json"),
                JsonSerializer.Serialize(outcome, new JsonSerializerOptions { WriteIndented = true }));
        }

        var summaryFile = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(summaryFile))
        {
            await File.AppendAllTextAsync(summaryFile, report);
        }

        return 0;
    }

    private static string BuildReport(SearchOutcome outcome, TimeSpan elapsed, IReadOnlyList<string> log)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## Price Compare: \"{outcome.Query}\", delivery to {outcome.Country.Name}");
        sb.AppendLine();
        sb.AppendLine($"{outcome.Offers.Count} offers in {elapsed.TotalSeconds:0.0}s, {log.Count} HTTP requests"
                      + (outcome.HiddenOutliers > 0 ? $", {outcome.HiddenOutliers} complete systems/bundles hidden." : "."));
        sb.AppendLine();

        sb.AppendLine("### Results (cheapest total first)");
        sb.AppendLine();
        if (outcome.Offers.Count == 0)
        {
            sb.AppendLine("_No offers._");
        }
        else
        {
            sb.AppendLine("| # | Shop | Price | Shipping | Total | Stock | Product | Via |");
            sb.AppendLine("|---|---|---:|---:|---:|---|---|---|");
            var i = 0;
            foreach (var o in outcome.Offers)
            {
                var shipping = o.ShippingCost switch { null => "?", 0m => "Free", var c => c.Value.ToString("C", Money) };
                var total = o.Total.ToString("C", Money) + (o.ShippingKnown ? "" : " + ?");
                var stock = o.InStock switch { true => "yes", false => "no", null => "" };
                var title = Cell(o.Title.Length > 70 ? o.Title[..70] + "..." : o.Title);
                var product = o.Url is null ? title : $"[{title}]({o.Url})";
                sb.AppendLine($"| {++i} | {Cell(o.Shop)} | {o.Price.ToString("C", Money)} | {shipping} | **{total}** | {stock} | {product} | {Cell(o.Source)} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("### Sources");
        sb.AppendLine();
        sb.AppendLine("| Source | Result | Offers | Time | Details |");
        sb.AppendLine("|---|---|---:|---:|---|");
        foreach (var p in outcome.Providers.OrderBy(p => p.ProviderName))
        {
            sb.AppendLine($"| {Cell(p.ProviderName)} | {p.State} | {p.Offers.Count} | {p.Elapsed.TotalSeconds:0.0}s | {Cell(p.Message ?? "")} |");
        }

        sb.AppendLine();
        sb.AppendLine("<details><summary>HTTP requests</summary>");
        sb.AppendLine();
        sb.AppendLine("```");
        foreach (var line in log)
        {
            sb.AppendLine(line);
        }

        sb.AppendLine("```");
        sb.AppendLine("</details>");
        return sb.ToString();
    }

    private static string Cell(string s) => s.Replace("|", "/").Replace("\n", " ").Replace("\r", " ");

    private static string? Arg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>Serves pages from a --dump folder: requests.log maps each URL to its numbered file.</summary>
internal sealed partial class ReplayFetcher : IHttpFetcher
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(\d+)\s+200\s.*?\s(https?://\S+)\s*$")]
    private static partial Regex LogLineRx();

    public static ReplayFetcher Load(string folder)
    {
        var fetcher = new ReplayFetcher();
        foreach (var line in File.ReadAllLines(Path.Combine(folder, "requests.log")))
        {
            var m = LogLineRx().Match(line);
            if (!m.Success)
            {
                continue;
            }

            var file = Directory.GetFiles(folder, $"{m.Groups[1].Value}_*.html").FirstOrDefault();
            if (file is not null)
            {
                fetcher._files[m.Groups[2].Value] = file;
            }
        }

        return fetcher;
    }

    public Task<string> GetStringAsync(Uri uri, string acceptLanguage, CancellationToken cancellationToken) =>
        _files.TryGetValue(uri.AbsoluteUri, out var file)
            ? File.ReadAllTextAsync(file, cancellationToken)
            : throw new FetchException(uri, 404);
}

/// <summary>Logs every request (status, size, time) and optionally saves response bodies for debugging.</summary>
internal sealed partial class RecordingFetcher(IHttpFetcher inner, string? dumpFolder) : IHttpFetcher
{
    private int _counter;

    public List<string> Log { get; } = [];

    [GeneratedRegex(@"(api_key=)[^&]+")]
    private static partial Regex ApiKeyRx();

    [GeneratedRegex(@"[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeRx();

    public async Task<string> GetStringAsync(Uri uri, string acceptLanguage, CancellationToken cancellationToken)
    {
        var n = Interlocked.Increment(ref _counter);
        var shown = ApiKeyRx().Replace(uri.AbsoluteUri, "$1***");
        var sw = Stopwatch.StartNew();
        try
        {
            var body = await inner.GetStringAsync(uri, acceptLanguage, cancellationToken);
            Add($"{n:00} 200  {body.Length,8:N0} chars {sw.ElapsedMilliseconds,6} ms  {shown}");

            if (dumpFolder is not null)
            {
                Directory.CreateDirectory(dumpFolder);
                var name = UnsafeRx().Replace($"{uri.Host}{uri.AbsolutePath}", "_").Trim('_');
                if (name.Length > 90)
                {
                    name = name[..90];
                }

                await File.WriteAllTextAsync(Path.Combine(dumpFolder, $"{n:00}_{name}.html"), body, cancellationToken);
            }

            return body;
        }
        catch (FetchException ex)
        {
            Add($"{n:00} {ex.StatusCode}  {"",8} chars {sw.ElapsedMilliseconds,6} ms  {shown}");
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Add($"{n:00} ERR  {ex.GetType().Name}: {ex.Message}  {shown}");
            throw;
        }
        catch (OperationCanceledException)
        {
            Add($"{n:00} TIMEOUT {sw.ElapsedMilliseconds,6} ms  {shown}");
            throw;
        }
    }

    private void Add(string line)
    {
        lock (Log)
        {
            Log.Add(line);
        }
    }
}
