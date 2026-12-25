using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using TwoSolution.LocalAiPilot.Host;

namespace TwoSolution.LocalAiPilot.Tests;

/// <summary>The real Startup in memory: no network (every outbound call goes to a FakeHttp), a temporary data folder,
/// the log captured.</summary>
public sealed class PilotFactory : WebApplicationFactory<Startup>
{
    public const string Key = "test-service-key-0123456789";
    public const string LocalAiKey = "localai-secret-key-abcdef";
    public const string SourceKey = "source-secret-key-uvwxyz";
    public FakeHttp Http { get; } = new();
    public string DataDir { get; } = Directory.CreateTempSubdirectory("lap-api-").FullName;
    public ConcurrentQueue<string> Log { get; } = new();
    public Dictionary<string, string?> Settings { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:Key"] = Key,
            ["Data:Dir"] = DataDir,
            ["Inference:BaseUrl"] = "http://localai.test:8080",
            ["Inference:ApiKey"] = LocalAiKey,
            ["Sources:acme:Url"] = "https://sources.example.org/acme/",
            ["Sources:acme:ApiKey"] = SourceKey,
            ["Swagger:Enabled"] = "true",
        }.Concat(Settings)));
        builder.ConfigureTestServices(s => s.AddSingleton(new OutboundHttp(Http)));
        builder.ConfigureLogging(l => l.AddProvider(new ListLogger(Log)).SetMinimumLevel(LogLevel.Trace));
    }

    public HttpClient Authorized()
    {
        var c = CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        return c;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    sealed class ListLogger(ConcurrentQueue<string> log) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => log.Enqueue(formatter(state, exception) + " " + exception);
        public void Dispose() { }
    }
}

/// <summary>The HTTP API over the real Startup: Bearer on /api and /sources, health without key, secrets never in a
/// response or the log, Swagger with the Bearer scheme, the validate endpoint, the weights.</summary>
public sealed class ApiTests : IDisposable
{
    readonly PilotFactory app = new();
    public void Dispose() => app.Dispose();
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static readonly string[] GetRoutes =
        ["/api/v1/status", "/api/v1/usecases", "/api/v1/state", "/api/v1/proposal", "/api/v1/benchmarks", "/api/v1/findings",
         "/api/v1/sources", "/api/v1/settings/weights", "/health", "/sources/localai-gallery/manifest", "/openapi/v1.json"];

    [Fact]
    public async Task HealthNeedsNoKeyAndSaysTheGalleryIsNotConnected()
    {
        var res = await app.CreateClient().GetAsync("/health", Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await res.Content.ReadAsStringAsync(Ct)).ShouldContain("not connected");
    }

    [Theory]
    [InlineData("/api/v1/sources")]
    [InlineData("/api/sources")]
    [InlineData("/sources/epoch/manifest")]
    public async Task ApiAndSourcesNeedTheBearerKey(string path)
    {
        var anon = app.CreateClient();
        (await anon.GetAsync(path, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        anon.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-key-wrong-key-wrong");
        (await anon.GetAsync(path, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await app.Authorized().GetAsync(path, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task NoSecretIsEverReturnedOrLogged()
    {
        var c = app.Authorized();
        await c.PostAsync("/api/v1/benchmarks/refresh", null, Ct);
        foreach (var path in GetRoutes)
        {
            var body = await (await c.GetAsync(path, Ct)).Content.ReadAsStringAsync(Ct);
            body.ShouldNotContain(PilotFactory.LocalAiKey, customMessage: path);
            body.ShouldNotContain(PilotFactory.SourceKey, customMessage: path);
            body.ShouldNotContain(PilotFactory.Key, customMessage: path);
        }
        app.Log.ShouldNotBeEmpty();
        app.Log.ShouldAllBe(l => !l.Contains(PilotFactory.LocalAiKey) && !l.Contains(PilotFactory.SourceKey) && !l.Contains(PilotFactory.Key));
        // the keys were really used: LocalAI as Bearer, the source as Bearer
        app.Http.Requests.ShouldContain(r => r.RequestUri!.Host == "localai.test" && r.Headers.Authorization!.Parameter == PilotFactory.LocalAiKey);
        app.Http.Requests.ShouldContain(r => r.RequestUri!.Host == "sources.example.org" && r.Headers.Authorization!.Parameter == PilotFactory.SourceKey);
    }

    [Fact]
    public async Task ApplyWithoutAReachableLocalAiIs503()
    {
        var res = await app.Authorized().PostAsJsonAsync("/api/v1/apply", new { main = "qwen3-32b", fallback = "", who = "admin" }, Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await res.Content.ReadAsStringAsync(Ct)).ShouldContain("localai_not_connected");
    }

    [Fact]
    public async Task TheSelectionIsStored()
    {
        var c = app.Authorized();
        var res = await c.PutAsJsonAsync("/api/v1/selection", new { selected = new[] { "legal", "nonsense", "programming" } }, Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.OK);
        var state = JsonNode.Parse(await c.GetStringAsync("/api/v1/state", Ct))!;
        state["selected"]!.AsArray().Select(x => x!.GetValue<string>()).ShouldBe(["legal", "programming"]);
    }

    [Fact]
    public async Task SourcesListEnabledStateHostAndOverride()
    {
        var list = JsonNode.Parse(await app.Authorized().GetStringAsync("/api/v1/sources", Ct))!["sources"]!.AsArray();
        var epoch = list.Single(s => s!["id"]!.GetValue<string>() == "epoch")!;
        epoch["enabled"]!.GetValue<bool>().ShouldBeTrue();
        epoch["host"]!.GetValue<string>().ShouldBe("https://epoch.ai");
        epoch["host_overridden"]!.GetValue<bool>().ShouldBeFalse();
        var acme = list.Single(s => s!["id"]!.GetValue<string>() == "acme")!;
        acme["built_in"]!.GetValue<bool>().ShouldBeFalse();
        acme["host"]!.GetValue<string>().ShouldBe("https://sources.example.org");
    }

    [Fact]
    public async Task ValidateChecksAStaticSource()
    {
        app.Http.On("https://sources.example.org/acme/manifest.json", File.ReadAllText(FakeHttp.Repo("examples", "static-source", "manifest.json")));
        app.Http.On("https://sources.example.org/acme/results.json", File.ReadAllText(FakeHttp.Repo("examples", "static-source", "results.json")));
        var res = await app.Authorized().PostAsJsonAsync("/api/v1/sources/validate", new { url = "https://sources.example.org/acme/" }, Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.OK);
        var report = JsonNode.Parse(await res.Content.ReadAsStringAsync(Ct))!;
        report["valid"]!.GetValue<bool>().ShouldBeTrue(report.ToJsonString());
        (await app.Authorized().PostAsJsonAsync("/api/v1/sources/validate", new { url = "http://plain.example/" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task WeightsShowTheDefaultsAndTheOverrides()
    {
        app.Settings["Weights:Signals:CuratedCapabilityBonus"] = "3";
        var w = JsonNode.Parse(await app.Authorized().GetStringAsync("/api/v1/settings/weights", Ct))!;
        w.ToJsonString().ShouldContain("\"curated_capability_bonus\":3");
        w.ToJsonString().ShouldContain("swe_bench_verified");
    }

    [Fact]
    public async Task SwaggerDocumentsBothApisWithTheBearerScheme()
    {
        var c = app.CreateClient();
        (await c.GetAsync("/swagger/index.html", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var v1 = await c.GetStringAsync("/openapi/v1.json", Ct);
        v1.ShouldContain("\"Bearer\"");
        v1.ShouldContain("/api/v1/proposal");
        (await c.GetStringAsync("/openapi/source-protocol.json", Ct)).ShouldContain("/sources/{id}/manifest");
        (await c.GetAsync("/spec/schemas/manifest.schema.json", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await c.GetStringAsync("/swagger/index.html", Ct)).ShouldContain("/assets/local-ai-pilot-icon.svg");
        (await c.GetAsync("/assets/local-ai-pilot-icon.svg", Ct)).Content.Headers.ContentType!.MediaType.ShouldBe("image/svg+xml");
    }
}
