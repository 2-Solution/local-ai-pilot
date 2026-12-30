using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Shouldly;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard;
using TwoSolution.LocalAiWizard.Infrastructure;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>Source Protocol v1: built-in connectors conform to the schemas, an external static source works, invalid
/// records are dropped and counted, one failing source never stops the others.</summary>
public sealed class SourceProtocolTests : IDisposable
{
    readonly SourceTestKit kit = new();
    public void Dispose() => kit.Dispose();

    const string Static = "https://sources.example.org/acme/";

    SourceTestKit WithStaticExample(string? results = null)
    {
        kit.Http.On(Static + "manifest.json", File.ReadAllText(FakeHttp.Repo("examples", "static-source", "manifest.json")));
        kit.Http.On(Static + "results.json", results ?? File.ReadAllText(FakeHttp.Repo("examples", "static-source", "results.json")));
        return kit;
    }

    [Theory]
    [InlineData("epoch")]
    [InlineData("lmarena")]
    [InlineData("bfcl")]
    [InlineData("whichllm")]
    public async Task BuiltInBenchmarkConnectorsDeliverValidEveryEvalEverRecords(string id)
    {
        kit.Only(id).WithBenchmarkFixtures();
        var source = kit.Registry().Sources.Single(s => s.Id == id);
        var manifest = await source.Source.ManifestAsync(TestContext.Current.CancellationToken);
        ProtocolSchemas.Manifest.Validate(JsonSerializer.SerializeToNode(manifest)).ShouldBeEmpty();
        var doc = await source.Source.ResultsAsync(TestContext.Current.CancellationToken);
        doc.Items.ShouldNotBeEmpty();
        foreach (var r in doc.Items)
            ProtocolSchemas.EvalRecord.Validate(JsonSerializer.SerializeToNode(r)).ShouldBeEmpty(r.EvaluationId);
    }

    [Fact]
    public async Task MappingConnectorsDeliverValidMappings()
    {
        kit.Only("whichllm-tables", "whichllm", "overrides").WithBenchmarkFixtures();
        foreach (var s in kit.Registry().Sources.Where(s => s.Enabled && s.Kinds.Contains(SourceKinds.Mapping)))
        {
            var doc = await s.Source.MappingsAsync(TestContext.Current.CancellationToken);
            doc.Items.ShouldNotBeEmpty(s.Id);
            foreach (var m in doc.Items) ProtocolSchemas.Mapping.Validate(JsonSerializer.SerializeToNode(m)).ShouldBeEmpty(s.Id);
        }
    }

    [Fact]
    public async Task WhichllmTakesOnlyIndependentValuesWithALinkAndADate()
    {
        kit.Only("whichllm").WithBenchmarkFixtures();
        var src = kit.Registry().Sources.Single(s => s.Id == "whichllm").Source;
        var ct = TestContext.Current.CancellationToken;
        var manifest = await src.ManifestAsync(ct);
        manifest.Origin.ShouldBe(SourceOrigins.Community);
        manifest.Kinds.ShouldBe([SourceKinds.Benchmark, SourceKinds.Mapping, SourceKinds.Measurement]);
        var results = await src.ResultsAsync(ct);
        var rows = SourceReader.RowsOf("whichllm", results.Items);
        rows.Count.ShouldBe(27);                                                // livebench.json models; the 35 carryover hand estimates are left out
        rows.ShouldAllBe(r => r.Benchmark == "livebench" && r.Url != "" && r.Date == "2026-01-08");
        rows.ShouldNotContain(r => r.Model == "Qwen/QwQ-32B");                  // a carryover entry
        var m = await src.MeasurementsAsync(ct);
        m.Items.Count.ShouldBe(8);                                              // the reference model's runs
        m.Dropped.ShouldBe(4);                                                  // runs of files that name no model
        m.Items.ShouldAllBe(x => x.Model == WhichllmDataConnector.ReferenceModel && x.SourceUrl!.StartsWith("https://github.com/ggml-org/llama.cpp/discussions/"));
        foreach (var x in m.Items) ProtocolSchemas.Measurement.Validate(JsonSerializer.SerializeToNode(x)).ShouldBeEmpty();
        // nothing derived from Artificial Analysis is ever requested
        kit.Http.Requests.ShouldNotContain(r => r.RequestUri!.AbsolutePath.Contains("aa_index") || r.RequestUri.AbsolutePath.Contains("aa_evals")
                                                 || r.RequestUri.AbsolutePath.Contains("index.json") || r.RequestUri.AbsolutePath.Contains("vision"));
    }

    [Fact]
    public void AMirrorOfTheSameBenchmarkIsOneWitness()
    {
        // LiveBench from its own source and whichllm's copy: one value per model and benchmark, so the copy cannot
        // outvote another source in the consensus check (ADR 0012)
        var src = new[] { "livebench-direct", "whichllm", "a", "b" }.Select(id => new Domain.BenchmarkSource(id, id, "", "", "2026-12-01", false, null,
            Domain.SourceOrigin.Independent, 1, "", "benchmark")).ToList();
        var rows = new List<Domain.BenchmarkRow>();
        for (var i = 0; i < 12; i++)
        {
            rows.Add(new Domain.BenchmarkRow("a", Domain.BenchmarkCatalog.Eci, $"org/m{i}", 100 + i * 5));
            rows.Add(new Domain.BenchmarkRow("b", Domain.BenchmarkCatalog.ArenaOverall, $"org/m{i}", 1200 + i * 20));
            rows.Add(new Domain.BenchmarkRow("livebench-direct", Domain.BenchmarkCatalog.LiveBench, $"org/m{i}", 30 + i * 3));
            rows.Add(new Domain.BenchmarkRow("whichllm", Domain.BenchmarkCatalog.LiveBench, $"org/m{i}", 30 + i * 3));
        }
        var book = new Domain.BenchmarkBook("2026-12-25", src, rows);
        book.Rows.ShouldBe(36);                                                 // 3 benchmarks x 12 models, the copy merged
        book.ConsensusBySource.Keys.Count(k => k is "livebench-direct" or "whichllm").ShouldBeLessThanOrEqualTo(1);
    }

    [Fact]
    public async Task TheExampleStaticSourceIsValid()
    {
        WithStaticExample().Only();
        var report = await new ValidateSourceUseCase(kit.Ports()).ExecuteAsync(new ValidateSourceRequest(Static), TestContext.Current.CancellationToken);
        report.Value.ShouldNotBeNull();
        report.Value.Errors.ShouldBeEmpty();
        report.Value.Valid.ShouldBeTrue(JsonSerializer.Serialize(report.Value.Kinds));
        var results = report.Value.Kinds.Single(k => k.Kind == "benchmark");
        results.Items.ShouldBe(2);
        results.Dropped.ShouldBe(0);
    }

    [Fact]
    public async Task InvalidRecordsAreDroppedAndCounted()
    {
        var arr = JsonNode.Parse(File.ReadAllText(FakeHttp.Repo("examples", "static-source", "results.json")))!.AsArray();
        var bad = arr[1]!.DeepClone().AsObject();
        bad.Remove("model_info");                         // required by the Every Eval Ever schema
        arr.Add(bad);
        arr.Add(JsonValue.Create("not a record"));
        WithStaticExample(arr.ToJsonString());
        kit.Options.Items["acme"] = new SourceRefOptions { Url = Static };
        var src = kit.Registry().Sources.Single(s => s.Id == "acme");
        var doc = await src.Source.ResultsAsync(TestContext.Current.CancellationToken);
        doc.Items.Count.ShouldBe(2);
        doc.Dropped.ShouldBe(2);
        doc.Errors!.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task AFailingSourceDoesNotStopTheOthers()
    {
        kit.Only("epoch").WithBenchmarkFixtures();
        WithStaticExample();
        kit.Options.Items["acme"] = new SourceRefOptions { Url = Static };
        kit.Options.Items["broken"] = new SourceRefOptions { Url = "https://down.example.org/src/" };
        kit.Http.Status("https://down.example.org/", HttpStatusCode.InternalServerError);
        var ports = kit.Ports();
        var outcome = await new RefreshBenchmarksUseCase(ports).ExecuteAsync(TestContext.Current.CancellationToken);
        outcome.IsOk.ShouldBeTrue();
        outcome.Value!.Sources.Select(s => s.Id).ShouldBe(["acme", "epoch"], ignoreOrder: true);
        var list = await new ListSourcesUseCase(ports).ExecuteAsync(ct: TestContext.Current.CancellationToken);
        var broken = list.Sources.Single(s => s.Id == "broken");
        broken.Error.ShouldNotBeNull();
        broken.Error.ShouldContain("500");
        list.Sources.Single(s => s.Id == "epoch").Rows.ShouldBeGreaterThan(100);
        list.Sources.Single(s => s.Id == "acme").Rows.ShouldBe(2);
    }

    [Fact]
    public async Task PlainHttpAndForeignRedirectsAreRefused()
    {
        kit.Options.Items["plain"] = new SourceRefOptions { Url = "http://intranet.example/src/" };
        kit.Options.Validate(Adapters.BuiltInSourceIds).ShouldContain(e => e.Contains("https"));
        kit.Options.AllowHttp.Add("intranet.example");
        kit.Options.Validate(Adapters.BuiltInSourceIds).ShouldBeEmpty();

        kit.Http.On(Static + "manifest", _ => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://evil.example.net/manifest") } });
        var s = kit.Registry().Open(Static);
        await Should.ThrowAsync<Exception>(() => s.ManifestAsync(TestContext.Current.CancellationToken));
        kit.Http.Requests.ShouldNotContain(r => r.RequestUri!.Host == "evil.example.net");
    }

    [Fact]
    public async Task TheSourceKeyIsSentAsBearerButNeverListed()
    {
        WithStaticExample();
        kit.Only();
        kit.Options.Items["acme"] = new SourceRefOptions { Url = Static, ApiKey = "secret-source-key-123" };
        var ports = kit.Ports();
        await ports.Sources.Sources.Single(s => s.Id == "acme").Source.ManifestAsync(TestContext.Current.CancellationToken);
        kit.Http.Requests.ShouldContain(r => r.Headers.Authorization != null && r.Headers.Authorization.Parameter == "secret-source-key-123");
        var json = JsonSerializer.Serialize(await new ListSourcesUseCase(ports).ExecuteAsync(ct: TestContext.Current.CancellationToken));
        json.ShouldNotContain("secret-source-key-123");
    }
}

/// <summary>The Sources dictionary: every built-in can be switched off and pointed at another host; any other id is an
/// external source and needs a Url; environment variables and the overlay folder override appsettings.</summary>
public sealed class SourceOptionsTests : IDisposable
{
    readonly SourceTestKit kit = new();
    public void Dispose() => kit.Dispose();

    [Fact]
    public void EveryBuiltInIsListedWithItsDefaultHost()
    {
        var r = kit.Registry();
        r.BuiltIns.Select(b => b.Id).ShouldBe(Adapters.BuiltInSourceIds);
        r.BuiltIns.Single(b => b.Id == "epoch").Host.ShouldBe("https://epoch.ai");
        r.BuiltIns.Single(b => b.Id == "epoch").HostOverridden.ShouldBeFalse();
        r.BuiltIns.Single(b => b.Id == "artificial-analysis").Enabled.ShouldBeFalse();   // off by default (terms)
    }

    [Fact]
    public void ABuiltInCanBeDisabled()
    {
        kit.Options.Items["epoch"] = new SourceRefOptions { Enabled = false };
        kit.Registry().Sources.Single(s => s.Id == "epoch").Enabled.ShouldBeFalse();
    }

    [Fact]
    public async Task AnOverriddenHostKeepsTheConnectorPath()
    {
        kit.Options.Items["epoch"] = new SourceRefOptions { Url = "https://mirror.example.org/epoch/" };
        kit.Http.On("https://mirror.example.org/epoch/data/benchmark_data.zip", FakeHttp.Fixture("epoch_benchmark_data.zip"), "application/zip");
        var s = kit.Registry().Sources.Single(x => x.Id == "epoch");
        s.Host.ShouldBe("https://mirror.example.org");
        s.HostOverridden.ShouldBeTrue();
        (await s.Source.ResultsAsync(TestContext.Current.CancellationToken)).Items.ShouldNotBeEmpty();
        kit.Http.Requests.ShouldAllBe(r => r.RequestUri!.Host == "mirror.example.org");
    }

    [Fact]
    public void AnExternalIdWithoutUrlFails()
    {
        kit.Options.Items["my-lab"] = new SourceRefOptions();
        var errors = kit.Options.Validate(Adapters.BuiltInSourceIds);
        errors.ShouldContain(e => e.Contains("Sources:my-lab") && e.Contains("needs a Url"));
        kit.Registry().ConfigError.ShouldNotBeNull();
    }

    [Fact]
    public void AnInvalidReloadKeepsTheLastValidSet()
    {
        var opts = new SourcesOptions();
        var r = Adapters.Sources(() => opts, () => kit.DataDir, kit.Inference, new InferenceOptions(), null, kit.Http);
        r.Sources.Count.ShouldBe(Adapters.BuiltInSourceIds.Count);
        opts = new SourcesOptions { Items = { ["broken id!"] = new SourceRefOptions { Url = "https://x.example" } } };
        r.Sources.Count.ShouldBe(Adapters.BuiltInSourceIds.Count);
        r.ConfigError.ShouldNotBeNull();
        r.ConfigError.ShouldContain("last valid one stays");
    }

    [Fact]
    public void EnvironmentVariablesAndTheOverlayFolderOverrideAppsettings()
    {
        var overlay = Directory.CreateDirectory(Path.Combine(kit.DataDir, "sources.d")).FullName;
        File.WriteAllText(Path.Combine(overlay, "lab.json"), """
            { "Sources": { "acme": { "Url": "https://sources.example.org/acme/", "Weight": 0.8 }, "bfcl": { "Enabled": false } } }
            """);
        var appsettings = Path.Combine(kit.DataDir, "appsettings.json");
        File.WriteAllText(appsettings, $$"""
            { "Sources": { "epoch": { "Enabled": true }, "lmarena": { "Enabled": true } }, "SourceSettings": { "OverlayDir": "{{overlay}}" } }
            """);
        Environment.SetEnvironmentVariable("LAPTEST_Sources__epoch__Enabled", "false");
        var b = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddJsonFile(appsettings).AddEnvironmentVariables("LAPTEST_");
        LocalAiWizard.OverlayConfiguration.AddOverlay(b);                        // as the host does: after the JSON files, before the variables
        var o = OptionsSetup.BindSources(b.Build());
        o.Items["epoch"].Enabled.ShouldBeFalse();          // the environment variable wins over appsettings
        o.Items["lmarena"].Enabled.ShouldBeTrue();
        o.Items["bfcl"].Enabled.ShouldBeFalse();           // from the overlay folder
        o.Items["acme"].Url.ShouldBe("https://sources.example.org/acme/");
        o.Items["acme"].Weight.ShouldBe(0.8);
    }

    [Fact]
    public void APlainScalarListValueBindsToTheListProperty()
    {
        // A list written as one scalar (env `SourceSettings__AllowHttp=aipc-center`, JSON "AllowHttp": "host", an
        // overlay entry "AllowHttp": "host") must bind like the indexed form: the configuration binder does not
        // split a scalar, so BindSources does it. A plain scalar list value silently bound to an empty list and
        // broke validation of http sources on internal hosts (0.1.1).
        var file = Path.Combine(kit.DataDir, "appsettings.json");
        var overlay = Directory.CreateDirectory(Path.Combine(kit.DataDir, "sources.d")).FullName;
        foreach (var (raw, expected) in new (string, string[])[]
        {
            (""""{"SourceSettings":{"AllowHttp":"aipc-center"}}"""", ["aipc-center"]),
            (""""{"SourceSettings":{"AllowHttp":["aipc-center","other"]}}"""", ["aipc-center", "other"]),
        })
        {
            File.WriteAllText(file, raw);
            var o = OptionsSetup.BindSources(new ConfigurationBuilder().AddJsonFile(file).Build());
            o.AllowHttp.ShouldBe(expected);
        }
        File.WriteAllText(Path.Combine(overlay, "lab.json"), """{ "SourceSettings": { "AllowHttp": "overlay-host" } }""");
        File.WriteAllText(file, $$"""{ "SourceSettings": { "OverlayDir": "{{overlay}}" } }""");
        var ob = new ConfigurationBuilder().AddJsonFile(file).AddEnvironmentVariables();
        LocalAiWizard.OverlayConfiguration.AddOverlay(ob);                       // as the host does: the overlay folder sits between JSON and env
        var oc = ob.Build();
        OptionsSetup.BindSources(oc).AllowHttp.ShouldBe(["overlay-host"]);

        Environment.SetEnvironmentVariable("LAPTEST_SourcesSettings__AllowHttp", "env-host");
        try
        {
            OptionsSetup.BindSources(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["SourceSettings:AllowHttp"] = "env-host" })
                .AddEnvironmentVariables("LAPTEST_").Build())
                .AllowHttp.ShouldBe(["env-host"]);           // the environment variable wins over an earlier layer
        }
        finally { Environment.SetEnvironmentVariable("LAPTEST_SourcesSettings__AllowHttp", null); }
    }
}
