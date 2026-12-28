using System.Net;
using System.Net.Http.Headers;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>A fetched document: status (200, 304 or 404), body, Last-Modified and ETag.</summary>
internal sealed record Fetched(HttpStatusCode Status, byte[] Body, DateTimeOffset? LastModified, string? ETag);

/// <summary>Fetches a source's documents safely: https only (http only for hosts in SourceSettings:AllowHttp), redirects
/// followed by hand and only to the same host, a time limit and a size limit, the source's key as Bearer token (never
/// logged). A source's data is only ever parsed as data.</summary>
internal sealed class SafeFetcher
{
    public const int MaxRedirects = 5;
    readonly HttpClient http;
    readonly Func<Uri, bool> allowed;
    readonly string? key;
    readonly long maxBytes;
    readonly TimeSpan timeout;
    readonly IReadOnlyDictionary<string, string>? headers;

    public SafeFetcher(Func<Uri, bool> allowed, string? key, TimeSpan timeout, long maxBytes, HttpMessageHandler? handler = null,
                       IReadOnlyDictionary<string, string>? headers = null)
    {
        this.allowed = allowed;
        this.key = key;
        this.timeout = timeout;
        this.maxBytes = maxBytes;
        this.headers = headers;
        http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All },
                              disposeHandler: handler is null) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"LocalAI-Wizard/{typeof(SafeFetcher).Assembly.GetName().Version?.ToString(3)} (+https://github.com/2-Solution/localai-wizard)");
    }

    public async Task<Fetched> GetAsync(string url, string? etag = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw new ArgumentException($"not an absolute URL: {url}");
        if (!allowed(uri)) throw new ArgumentException($"URL not allowed (https only, http only for listed hosts): {uri.GetLeftPart(UriPartial.Path)}");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var host = uri.Host;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            foreach (var (k, v) in headers ?? new Dictionary<string, string>()) req.Headers.TryAddWithoutValidation(k, v);
            if (etag is not null) req.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if ((int)res.StatusCode is >= 300 and < 400 && res.StatusCode != HttpStatusCode.NotModified)
            {
                var loc = res.Headers.Location ?? throw new HttpRequestException("redirect without a location", null, res.StatusCode);
                var next = loc.IsAbsoluteUri ? loc : new Uri(uri, loc);
                if (!string.Equals(next.Host, host, StringComparison.OrdinalIgnoreCase)) throw new HttpRequestException($"redirect to another host ({next.Host}) refused");
                if (!allowed(next)) throw new HttpRequestException("redirect to a URL that is not allowed refused");
                uri = next;
                continue;
            }
            if (res.StatusCode == HttpStatusCode.NotModified) return new Fetched(res.StatusCode, [], null, etag);
            if (res.StatusCode == HttpStatusCode.NotFound) return new Fetched(res.StatusCode, [], null, null);
            if (!res.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)res.StatusCode}", null, res.StatusCode);
            if (res.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException($"the document is larger than {maxBytes} bytes");
            await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
            using var ms = new MemoryStream();
            var buf = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buf, cts.Token)) > 0)
            {
                if (ms.Length + n > maxBytes) throw new InvalidDataException($"the document is larger than {maxBytes} bytes");
                ms.Write(buf, 0, n);
            }
            return new Fetched(res.StatusCode, ms.ToArray(), res.Content.Headers.LastModified, res.Headers.ETag?.ToString());
        }
        throw new HttpRequestException("too many redirects");
    }

    /// <summary>The body of a document that must exist.</summary>
    public async Task<Fetched> GetRequiredAsync(string url, CancellationToken ct = default)
    {
        var f = await GetAsync(url, null, ct);
        return f.Status == HttpStatusCode.NotFound ? throw new HttpRequestException("HTTP 404", null, HttpStatusCode.NotFound) : f;
    }
}
