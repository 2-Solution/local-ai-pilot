using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Shouldly;
using TwoSolution.LocalAiWizard;
using TwoSolution.LocalAiWizard.Host;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The real Startup in memory: no network (every outbound call goes to a FakeHttp), a temporary data folder,
/// the log captured.</summary>
public sealed class WizardFactory : WebApplicationFactory<Startup>
{
    /// <summary>The test classes that start the host run one after the other: Serilog's logger is static, so the host
    /// started last takes the log lines of every other one.</summary>
    public const string OneHostAtATime = "host";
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
        // the test runs from the UnitTests output folder (the Host's content roots resolve against the working
        // directory otherwise); the Host's content lands there next to appsettings.json, spec/ and assets/
        builder.UseContentRoot(AppContext.BaseDirectory);
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Api:Key"] = Key,
            ["Data:Dir"] = DataDir,
            ["Inference:BaseUrl"] = "http://localai.test:8080",
            ["Inference:ApiKey"] = LocalAiKey,
            ["Sources:acme:Url"] = "https://sources.example.org/acme/",
            ["Sources:acme:ApiKey"] = SourceKey,
            ["Swagger:Enabled"] = "true",
            ["Serilog:MinimumLevel:Default"] = "Verbose",
            ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = "Verbose",
            ["Serilog:MinimumLevel:Override:Microsoft.Extensions.Http"] = "Verbose",
            ["Serilog:MinimumLevel:Override:System.Net.Http.HttpClient"] = "Verbose",
            ["Serilog:MinimumLevel:Override:Polly"] = "Verbose",
        }.Concat(Settings).GroupBy(x => x.Key).Select(g => g.Last())));
        builder.ConfigureTestServices(s =>
        {
            s.AddSingleton(new Outbound.OutboundHttp(Http));
            s.AddSingleton<Serilog.Core.ILogEventSink>(new MemorySink(Log));     // Serilog's ReadFrom.Services picks it up
            s.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter>(new BoomFilter());
        });
    }

    public HttpClient Authorized()
    {
        var c = CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        return c;
    }

    /// <summary>The address of the in-memory server (the typed client of the ADR 0019 package talks to it).</summary>
    public string ServerAddress => Server.BaseAddress.ToString();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A route that throws (behind the real pipeline) to prove a 500 never shows the exception.</summary>
    sealed class BoomFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public const string Secret = "internal-detail-never-shown";
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next)
            => app =>
            {
                next(app);
                app.Use(async (ctx, n) => { if (ctx.Request.Path == "/boom") throw new InvalidOperationException(Secret); await n(); });
            };
    }

    /// <summary>Every log event as JSON (message, rendered message, all properties, exception): what a log store would
    /// keep, so a secret anywhere in an event is found.</summary>
    sealed class MemorySink(ConcurrentQueue<string> log) : Serilog.Core.ILogEventSink
    {
        static readonly Serilog.Formatting.Compact.CompactJsonFormatter Json = new();
        public void Emit(Serilog.Events.LogEvent e)
        {
            using var w = new StringWriter();
            Json.Format(e, w);
            log.Enqueue(w + " " + e.RenderMessage());
        }
    }
}

/// <summary>The HTTP API over the real Startup: Bearer on /api and /sources, health without key, secrets never in a
/// response or the log, Swagger with the Bearer scheme, the validate endpoint, the weights.</summary>
[Collection(WizardFactory.OneHostAtATime)]
public sealed class ApiTests : IDisposable
{
    readonly WizardFactory app = new();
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
    public async Task EveryRequestCarriesACorrelationId()
    {
        var c = app.CreateClient();
        var res = await c.GetAsync("/health", Ct);
        res.Headers.GetValues(Logging.CorrelationHeader).Single().Length.ShouldBe(32);    // generated
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/sources");
        req.Headers.Add(Logging.CorrelationHeader, "caller-abc-123");
        res = await c.SendAsync(req, Ct);
        res.Headers.GetValues(Logging.CorrelationHeader).Single().ShouldBe("caller-abc-123");
        req = new HttpRequestMessage(HttpMethod.Get, "/health");
        req.Headers.Add(Logging.CorrelationHeader, "bad id with spaces");
        (await c.SendAsync(req, Ct)).Headers.GetValues(Logging.CorrelationHeader).Single().ShouldNotBe("bad id with spaces");
        // the request log and the auth failure carry it, with the application, version and environment
        app.Log.ShouldContain(l => l.Contains("caller-abc-123") && l.Contains("Unauthorized request"));
        app.Log.ShouldContain(l => l.Contains("\"Application\":\"LocalAI-Wizard\"") && l.Contains("\"Environment\":\"Testing\"") && l.Contains("\"Version\""));
    }

    [Fact]
    public async Task AWrongTokenIsNeverLogged()
    {
        const string sent = "attacker-token-should-never-appear-9876";
        var anon = app.CreateClient();
        anon.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", sent);
        (await anon.GetAsync("/api/v1/proposal?usecases=programming", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        app.Log.ShouldContain(l => l.Contains("Unauthorized request") && l.Contains("wrong or malformed key"));
        app.Log.ShouldAllBe(l => !l.Contains(sent) && !l.Contains("Authorization"));
    }

    [Theory]
    [InlineData(null, "old-variable-key-0123456789", "old-variable-key-0123456789", true)]
    [InlineData("", "old-variable-key-0123456789", "old-variable-key-0123456789", true)]
    [InlineData("new-variable-key-0123456789", "old-variable-key-0123456789", "new-variable-key-0123456789", false)]
    public async Task TheKeyVariableFromBeforeTheRenameStillWorks(string? now, string old, string valid, bool warned)
    {
        // ADR 0020: LOCAL_AI_PILOT_API_KEY of installations up to 0.2.x; the new name wins, the old one is named in the log
        using var f = new WizardFactory();
        f.Settings["Api:Key"] = null;
        f.Settings["LOCALAI_WIZARD_API_KEY"] = now;
        f.Settings["LOCAL_AI_PILOT_API_KEY"] = old;
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", valid);
        (await c.GetAsync("/api/v1/state", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "some-other-key-0123456789");
        (await c.GetAsync("/api/v1/state", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        f.Log.Any(l => l.Contains("LOCAL_AI_PILOT_API_KEY") && l.Contains("please rename it to")).ShouldBe(warned);
        f.Log.ShouldAllBe(l => !l.Contains(old) && !l.Contains(valid));
    }

    [Fact]
    public async Task TheStartupSummaryNamesNoKey()
    {
        await app.CreateClient().GetAsync("/health", Ct);
        var start = app.Log.First(l => l.Contains("starting: inference"));
        start.ShouldContain("http://localai.test:8080/");
        start.ShouldContain("\"InferenceKeySet\":true");
        start.ShouldNotContain(WizardFactory.LocalAiKey);
        start.ShouldNotContain(WizardFactory.Key);
    }

    [Fact]
    public async Task NoSecretIsEverReturnedOrLogged()
    {
        var c = app.Authorized();
        await c.PostAsync("/api/v1/benchmarks/refresh", null, Ct);
        foreach (var path in GetRoutes)
        {
            var body = await (await c.GetAsync(path, Ct)).Content.ReadAsStringAsync(Ct);
            body.ShouldNotContain(WizardFactory.LocalAiKey, customMessage: path);
            body.ShouldNotContain(WizardFactory.SourceKey, customMessage: path);
            body.ShouldNotContain(WizardFactory.Key, customMessage: path);
        }
        app.Log.ShouldNotBeEmpty();
        app.Log.ShouldAllBe(l => !l.Contains(WizardFactory.LocalAiKey) && !l.Contains(WizardFactory.SourceKey) && !l.Contains(WizardFactory.Key));
        // the keys were really used: LocalAI as Bearer, the source as Bearer
        app.Http.Requests.ShouldContain(r => r.RequestUri!.Host == "localai.test" && r.Headers.Authorization!.Parameter == WizardFactory.LocalAiKey);
        app.Http.Requests.ShouldContain(r => r.RequestUri!.Host == "sources.example.org" && r.Headers.Authorization!.Parameter == WizardFactory.SourceKey);
    }

    [Fact]
    public async Task ApplyWithoutAReachableLocalAiIs503()
    {
        var res = await app.Authorized().PostAsJsonAsync("/api/v1/apply", new { main = "qwen3-32b", fallback = "", who = "admin" }, Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await res.Content.ReadAsStringAsync(Ct)).ShouldContain("localai_not_connected");
    }

    [Fact]
    public async Task TheProposalSaysWhetherTheCallWasClose()
    {
        var p = JsonNode.Parse(await app.Authorized().GetStringAsync("/api/v1/proposal", Ct))!;
        p["plan"]!["close_call"]!.GetValue<bool>().ShouldBeFalse();
        p["plan"]!["variants"]!.AsArray().ShouldBeEmpty();
        (await app.CreateClient().GetStringAsync("/openapi/v1.json", Ct)).ShouldContain("VariantData");
    }

    [Fact]
    public async Task TheProposalTakesPlacementAndLimitsAndEchoesThem()
    {
        var c = app.Authorized();
        var p = JsonNode.Parse(await c.GetStringAsync("/api/v1/proposal?placement=ram&ram_gb=8", Ct))!;
        p["limits"]!["placement"]!.GetValue<string>().ShouldBe("ram");
        p["limits"]!["requested_ram_gb"]!.GetValue<double>().ShouldBe(8);
        p["limits"]!["ram_gb"]!.GetValue<double>().ShouldBeLessThanOrEqualTo(8);
        p["ram_bandwidth"]!["source"]!.GetValue<string>().ShouldBe("assumed");
        var computed = JsonNode.Parse(await c.GetStringAsync("/api/v1/proposal?ram_mts=6000&ram_channels=2", Ct))!;
        computed["ram_bandwidth"]!["source"]!.GetValue<string>().ShouldBe("computed");
        computed["ram_bandwidth"]!["value"]!.GetValue<double>().ShouldBe(67.2);
        (await c.GetAsync("/api/v1/proposal?ram_channels=99", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await c.GetAsync("/api/v1/proposal?placement=cloud", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await c.GetAsync("/api/v1/proposal?gpus=a", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await c.PostAsync("/api/v1/check?gpu_gb=-1", null, Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await app.CreateClient().GetStringAsync("/openapi/v1.json", Ct)).ShouldContain("no_candidate_for_placement");
    }

    [Fact]
    public async Task TheProposalTakesTheProposalCount()
    {
        // a machine the plan is made for (96 GB GPU, 128 GB RAM, as the domain tests' Gpu tier) and a connected
        // gallery with several candidates that all fit it, so the plan has alternatives to rank (ADR 0018)
        app.Settings["HostActions:BaseUrl"] = "http://host-actions.test:8090";
        app.Http.On("http://host-actions.test:8090/machine",
            """{"gpus": [{"index": 0, "name": "", "mem_total_mb": 98304, "mem_used_mb": 0}], "ram_gb": 128, "ram_used_gb": 0}""");
        app.Http.On("http://localai.test:8080/models/available",
            """
            [
              {"name": "coder-32b-instruct", "description": "Dense 32B chat model, 18GB", "tags": ["instruction-tuned", "coding"], "size": "18GB"},
              {"name": "moe-60b-a5b-instruct", "description": "MoE 60B-A5B, mixture-of-experts, reasoning, 34GB", "tags": ["instruction-tuned", "reasoning"], "size": "34GB"},
              {"name": "dense-14b-instruct", "description": "Dense 14B chat model, 8GB", "tags": ["instruction-tuned"], "size": "8GB"}
            ]
            """);
        app.Http.On("http://localai.test:8080/v1/models", """{"data": []}""");
        var c = app.Authorized();
        var p = JsonNode.Parse(await c.GetStringAsync("/api/v1/proposal?proposals=3", Ct))!;
        p["plan"]!["notes"]!.AsArray().ShouldContain(n => n!.GetValue<string>() == "ranked_options");
        var variants = p["plan"]!["variants"]!.AsArray();
        variants.Count.ShouldBeGreaterThanOrEqualTo(2);
        foreach (var v in variants)
        {
            v!["rank"]!.GetValue<int>().ShouldBeGreaterThan(0);
            v["gap"]!.GetValue<double>().ShouldBeGreaterThanOrEqualTo(0);
        }
        variants.ShouldContain(v => v!["recommended"]!.GetValue<bool>() && v["rank"]!.GetValue<int>() == 1);
        var bad = await c.GetAsync("/api/v1/proposal?proposals=0", Ct);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await bad.Content.ReadAsStringAsync(Ct)).ShouldContain("proposals_invalid");
        (await c.GetAsync("/api/v1/proposal?proposals=11", Ct)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await app.CreateClient().GetStringAsync("/openapi/v1.json", Ct)).ShouldContain("proposals_invalid");
    }

    [Fact]
    public async Task TheProposalTakesTheParallelRequests()
    {
        var c = app.Authorized();
        JsonNode.Parse(await c.GetStringAsync("/api/v1/proposal", Ct))!["limits"]!["concurrency"]!.GetValue<int>().ShouldBe(1);
        JsonNode.Parse(await c.GetStringAsync("/api/v1/proposal?concurrency=16", Ct))!["limits"]!["concurrency"]!.GetValue<int>().ShouldBe(16);
        var bad = await c.GetAsync("/api/v1/proposal?concurrency=0", Ct);
        bad.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await bad.Content.ReadAsStringAsync(Ct)).ShouldContain("concurrency_invalid");
        (await app.CreateClient().GetStringAsync("/openapi/v1.json", Ct)).ShouldContain("concurrency");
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
        (await c.GetStringAsync("/swagger/index.html", Ct)).ShouldContain("/assets/localai-wizard-icon.svg");
        (await c.GetAsync("/assets/localai-wizard-icon.svg", Ct)).Content.Headers.ContentType!.MediaType.ShouldBe("image/svg+xml");
    }

    static async Task<JsonNode> Problem(HttpResponseMessage res, HttpStatusCode status)
    {
        res.StatusCode.ShouldBe(status);
        res.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var p = JsonNode.Parse(await res.Content.ReadAsStringAsync(Ct))!;
        p["status"]!.GetValue<int>().ShouldBe((int)status);
        p["title"].ShouldNotBeNull();
        p["error"].ShouldNotBeNull();
        p["message"].ShouldNotBeNull();
        p["correlation_id"]!.GetValue<string>().ShouldBe(res.Headers.GetValues("X-Correlation-Id").Single());
        return p;
    }

    [Fact]
    public async Task EveryErrorIsAProblemDetailsAnswerWithTheCorrelationId()
    {
        var anon = app.CreateClient();
        (await Problem(await anon.GetAsync("/api/v1/state", Ct), HttpStatusCode.Unauthorized))["error"]!.GetValue<string>().ShouldBe("unauthorized");

        var c = app.Authorized();
        var apply = await Problem(await c.PostAsJsonAsync("/api/v1/apply", new { main = "qwen3-32b", fallback = "", who = "admin" }, Ct),
                                  HttpStatusCode.ServiceUnavailable);
        apply["error"]!.GetValue<string>().ShouldBe("localai_not_connected");
        apply["instance"]!.GetValue<string>().ShouldBe("/api/v1/apply");

        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/no-such-route");
        req.Headers.Add("X-Correlation-Id", "trace-me-42");
        var missing = await Problem(await c.SendAsync(req, Ct), HttpStatusCode.NotFound);
        missing["correlation_id"]!.GetValue<string>().ShouldBe("trace-me-42");
        missing["error"]!.GetValue<string>().ShouldBe("not_found");
    }

    [Fact]
    public async Task AnUnhandledErrorShowsNeitherMessageNorStack()
    {
        var res = await app.CreateClient().GetAsync("/boom", Ct);
        var p = await Problem(res, HttpStatusCode.InternalServerError);
        p["error"]!.GetValue<string>().ShouldBe("internal_error");
        p.ToJsonString().ShouldNotContain("internal-detail-never-shown");
        p.ToJsonString().ShouldNotContain("InvalidOperationException");
        // the log keeps it, with the correlation id
        app.Log.ShouldContain(l => l.Contains("internal-detail-never-shown") && l.Contains(p["correlation_id"]!.GetValue<string>()));
    }

    [Fact]
    public async Task LiveStartupAndReadyNeedNoKeyAndNameEachCheck()
    {
        var c = app.CreateClient();
        var live = JsonNode.Parse(await c.GetStringAsync("/health/live", Ct))!;
        live["status"]!.GetValue<string>().ShouldBe("Healthy");

        var startup = JsonNode.Parse(await c.GetStringAsync("/health/startup", Ct))!;
        startup["status"]!.GetValue<string>().ShouldBe("Healthy");
        startup["checks"]!.AsArray().Select(x => x!["name"]!.GetValue<string>()).ShouldBe(["database"]);

        var res = await c.GetAsync("/health/ready", Ct);
        res.StatusCode.ShouldBe(HttpStatusCode.OK);      // LocalAI unreachable and no snapshot yet: Degraded, still 200
        var ready = JsonNode.Parse(await res.Content.ReadAsStringAsync(Ct))!;
        ready["status"]!.GetValue<string>().ShouldBe("Degraded");
        var checks = ready["checks"]!.AsArray().ToDictionary(x => x!["name"]!.GetValue<string>(), x => x!);
        checks.Keys.Order().ShouldBe(["data", "database", "localai"]);
        checks["database"]["status"]!.GetValue<string>().ShouldBe("Healthy");
        checks["data"]["description"]!.GetValue<string>().ShouldContain("no snapshot yet");
        checks["database"]["duration_ms"].ShouldNotBeNull();

        var doc = await c.GetStringAsync("/openapi/v1.json", Ct);
        doc.ShouldContain("/health/ready");
        doc.ShouldContain("/health/live");
    }

    [Fact]
    public async Task AFailingDatabaseMakesReadinessFailWithoutShowingTheConnection()
    {
        using var broken = new WizardFactory();
        broken.Settings["Database:Provider"] = "postgres";
        broken.Settings["Database:ConnectionString"] = "Host=127.0.0.1;Port=1;Username=pilot;Password=db-secret-password;Timeout=2";
        var c = broken.CreateClient();
        (await c.GetAsync("/health/live", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        foreach (var path in new[] { "/health/ready", "/health/startup" })
        {
            var res = await c.GetAsync(path, Ct);
            res.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            var body = await res.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("Unhealthy");
            body.ShouldNotContain("db-secret-password");
            body.ShouldNotContain("127.0.0.1");
        }
        broken.Log.ShouldNotContain(l => l.Contains("db-secret-password"));
    }
}
