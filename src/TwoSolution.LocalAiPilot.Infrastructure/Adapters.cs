using Microsoft.Extensions.Logging;
using TwoSolution.LocalAiPilot.Abstractions.Ports;

namespace TwoSolution.LocalAiPilot.Infrastructure;

/// <summary>The adapters behind the ports, built from the options (the only public entry of this assembly besides the
/// options; the composition root wires them).</summary>
public static class Adapters
{
    /// <summary>The inference system of the configured provider (first: LocalAI).</summary>
    public static IInferenceSystem Inference(InferenceOptions opt, ChainOptions chain, HttpMessageHandler? handler = null, ILogger? log = null)
        => opt.Provider switch
        {
            InferenceOptions.LocalAi => new LocalAiClient(opt, chain, handler, log: log),
            _ => throw new ArgumentException($"inference provider '{opt.Provider}' is not supported"),
        };

    public static IHostActions HostActions(HostActionsOptions opt, string? serviceKey, HttpMessageHandler? handler = null)
        => new HostActionsClient(opt, serviceKey, handler);

    public static IStateStore Store(DataOptions opt) => new FileStateStore(opt.Dir);

    /// <summary>The source registry: current options on every use (reload without restart), built-in connectors plus
    /// the registered extra connectors, external Source Protocol v1 sources by Url.</summary>
    public static ISourceRegistry Sources(Func<SourcesOptions> options, Func<string> dataDir, IInferenceSystem inference, InferenceOptions inferenceOptions,
                                          IEnumerable<ISourceConnectorFactory>? extra = null, HttpMessageHandler? handler = null, Func<DateTimeOffset>? clock = null)
        => new SourceRegistry(options, dataDir, inference, inferenceOptions, extra, handler, clock);

    /// <summary>The ids of the built-in connectors.</summary>
    public static IReadOnlyList<string> BuiltInSourceIds => SourceRegistry.BuiltInIds;

    public static IClock Clock() => new SystemClock();

    public static IIdGenerator Ids() => new RandomIds();
}
