using TwoSolution.LocalAiPilot.Abstractions.Ports;

namespace TwoSolution.LocalAiPilot.Infrastructure;

/// <summary>The adapters behind the ports, built from the options (the only public entry of this assembly besides the
/// options; the composition root wires them).</summary>
public static class Adapters
{
    /// <summary>The LocalAI adapter: the catalog (its gallery) and the runtime, one client.</summary>
    public static (ICatalogSource Catalog, IModelRuntime Runtime) LocalAi(LocalAiOptions opt, ChainOptions chain, HttpMessageHandler? handler = null)
    {
        var c = new LocalAiClient(opt, chain, handler);
        return (c, c);
    }

    public static IHostActions HostActions(HostActionsOptions opt, string? serviceKey, HttpMessageHandler? handler = null)
        => new HostActionsClient(opt, serviceKey, handler);

    public static IStateStore Store(DataOptions opt) => new FileStateStore(opt.Dir);

    public static IModelMetadataSource HuggingFace(SourcesOptions opt, HttpMessageHandler? handler = null) => new HuggingFaceMetadata(opt, handler);

    /// <summary>Epoch AI, LMArena, BFCL and Artificial Analysis (off unless enabled with a key).</summary>
    public static IReadOnlyList<IBenchmarkSource> BenchmarkSources(SourcesOptions opt, HttpMessageHandler? handler = null) =>
    [
        new EpochSource(opt.Epoch, handler),
        new LmArenaSource(opt.LmArena, handler),
        new BfclSource(opt.Bfcl, handler),
        new ArtificialAnalysisSource(opt.ArtificialAnalysis, handler),
    ];

    /// <summary>The override table: the configured file, overrides.json in the data folder, else the bundled file.</summary>
    public static IOverrideTable Overrides(DataOptions opt, string bundled)
        => new FileOverrideTable(opt.OverridesFile, Path.Combine(opt.Dir, "overrides.json"), bundled);

    public static IClock Clock() => new SystemClock();

    public static IIdGenerator Ids() => new RandomIds();
}
