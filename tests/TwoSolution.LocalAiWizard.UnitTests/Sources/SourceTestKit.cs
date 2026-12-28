using NSubstitute;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Infrastructure;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>Builds registries and ports over a FakeHttp handler: no network, a temporary data folder.</summary>
public sealed class SourceTestKit : IDisposable
{
    public FakeHttp Http { get; } = new();
    public string DataDir { get; } = Directory.CreateTempSubdirectory("lap-test-").FullName;
    public SourcesOptions Options { get; set; } = new();
    public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    public IInferenceSystem Inference { get; } = Substitute.For<IInferenceSystem>();

    public SourceTestKit()
    {
        Inference.Provider.Returns("localai");
        Inference.GalleryAsync(Arg.Any<CancellationToken>()).Returns(new CatalogResult("localai-gallery", false, false, "LocalAI gallery not connected", [], null));
    }

    /// <summary>Only the given built-ins on (everything else off), plus extra entries.</summary>
    public SourceTestKit Only(params string[] ids)
    {
        foreach (var b in Adapters.BuiltInSourceIds) Options.Items[b] = new SourceRefOptions { Enabled = ids.Contains(b) };
        return this;
    }

    /// <summary>The Epoch, LMArena and BFCL fixtures at their default hosts.</summary>
    public SourceTestKit WithBenchmarkFixtures()
    {
        Http.On("https://epoch.ai/data/benchmark_data.zip", FakeHttp.Fixture("epoch_benchmark_data.zip"), "application/zip");
        var lm = FakeHttp.FixtureText("lmarena.json");
        Http.On("https://datasets-server.huggingface.co/filter", r =>
        {
            var q = Uri.UnescapeDataString(r.RequestUri!.Query);
            var body = q.Contains("'overall'", StringComparison.Ordinal) && q.Contains("offset=0&", StringComparison.Ordinal) ? lm : """{"rows":[]}""";
            return FakeHttp.Ok(System.Text.Encoding.UTF8.GetBytes(body), "application/json");
        });
        Http.On("https://gorilla.cs.berkeley.edu/data_overall.csv", FakeHttp.Fixture("bfcl.csv"), "text/csv");
        return WithWhichllm(FakeHttp.Fixture("whichllm_livebench.json"), FakeHttp.Fixture("whichllm_speed_runs.csv"));
    }

    /// <summary>whichllm's pinned data files; any other path of the repository answers 404 (nothing else is read).</summary>
    public SourceTestKit WithWhichllm(byte[] livebench, byte[] speedRuns)
    {
        var b = Infrastructure.WhichllmDataConnector.DefaultBase;
        Http.On(b + Infrastructure.WhichllmDataConnector.LiveBenchPath, livebench, "application/json");
        Http.On(b + Infrastructure.WhichllmDataConnector.SpeedPath, speedRuns, "text/csv");
        Http.On(b + Infrastructure.WhichllmDataConnector.NamesPath,
                File.ReadAllBytes(FakeHttp.Repo("src", "TwoSolution.LocalAiWizard.Infrastructure", "Bundled", "whichllm", "aa_names.json")), "application/json");
        Http.Status(b, System.Net.HttpStatusCode.NotFound);
        return this;
    }

    public ISourceRegistry Registry()
        => Adapters.Sources(() => Options, () => DataDir, Inference, new InferenceOptions(), null, Http, () => Now);

    public WizardPorts Ports(ISourceRegistry? registry = null)
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(_ => Now);
        var ids = Substitute.For<IIdGenerator>();
        ids.NewId().Returns(_ => Guid.NewGuid().ToString("N")[..8]);
        return new WizardPorts(Inference, Substitute.For<IHostActions>(), Adapters.Store(new DataOptions { Dir = DataDir }), registry ?? Registry(), clock, ids);
    }

    public void Dispose()
    {
        try { Directory.Delete(DataDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
