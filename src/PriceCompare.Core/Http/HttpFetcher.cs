using System.Net;

namespace PriceCompare.Core.Http;

public interface IHttpFetcher
{
    Task<string> GetStringAsync(Uri uri, string acceptLanguage, CancellationToken cancellationToken);
}

public sealed class FetchException(Uri uri, int statusCode)
    : Exception($"HTTP {statusCode} from {uri.Host}")
{
    public int StatusCode { get; } = statusCode;

    public Uri Uri { get; } = uri;
}

/// <summary>
/// Shared HTTP client: browser-like headers, cookies kept per app session, compressed responses.
/// The URL is never put in exception messages so API keys in query strings don't leak into the UI.
/// </summary>
public sealed class HttpFetcher : IHttpFetcher, IDisposable
{
    public const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const int MaxResponseBytes = 8 * 1024 * 1024;

    private readonly HttpClient _client;

    public HttpFetcher(TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = true,
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };

        _client = new HttpClient(handler)
        {
            Timeout = timeout ?? TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = MaxResponseBytes,
        };

        _client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
        _client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept",
            "text/html,application/xhtml+xml,application/xml;q=0.9,application/json;q=0.8,*/*;q=0.7");
    }

    public async Task<string> GetStringAsync(Uri uri, string acceptLanguage, CancellationToken cancellationToken)
    {
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException("Only http(s) URLs are allowed.", nameof(uri));
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);

        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new FetchException(uri, (int)response.StatusCode);
        }

        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _client.Dispose();
}
