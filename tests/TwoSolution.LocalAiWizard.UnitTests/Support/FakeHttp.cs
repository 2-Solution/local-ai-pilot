using System.Collections.Concurrent;
using System.Net;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>An HTTP handler that answers from a table (URL prefix -> response) and records every request; unknown URLs
/// get 404. No network.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    readonly List<(string Prefix, Func<HttpRequestMessage, HttpResponseMessage> Answer)> routes = [];
    public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

    public FakeHttp On(string prefix, Func<HttpRequestMessage, HttpResponseMessage> answer) { routes.Add((prefix, answer)); return this; }
    public FakeHttp On(string prefix, byte[] body, string type = "application/octet-stream") => On(prefix, _ => Ok(body, type));
    public FakeHttp On(string prefix, string body, string type = "application/json") => On(prefix, _ => Ok(System.Text.Encoding.UTF8.GetBytes(body), type));
    public FakeHttp Status(string prefix, HttpStatusCode code) => On(prefix, _ => new HttpResponseMessage(code) { Content = new StringContent("") });

    public static HttpResponseMessage Ok(byte[] body, string type)
        => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) { Headers = { ContentType = new(type) } } };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        var url = request.RequestUri!.ToString();
        // the longest matching prefix wins
        var r = routes.Where(x => url.StartsWith(x.Prefix, StringComparison.Ordinal)).OrderByDescending(x => x.Prefix.Length).FirstOrDefault();
        return Task.FromResult(r.Answer is null ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") } : r.Answer(request));
    }

    /// <summary>A fixture file of the test project.</summary>
    public static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    public static string FixtureText(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    /// <summary>The repository root (for examples/ and spec/).</summary>
    public static string Repo(params string[] parts)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "LocalAiWizard.slnx"))) d = d.Parent;
        return Path.Combine([d?.FullName ?? throw new InvalidOperationException("repository root not found"), .. parts]);
    }
}
