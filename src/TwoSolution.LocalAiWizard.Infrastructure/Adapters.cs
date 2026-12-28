using Microsoft.Extensions.Logging;
using TwoSolution.LocalAiWizard.Abstractions.Ports;

namespace TwoSolution.LocalAiWizard.Infrastructure;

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

    /// <summary>The state store on EF Core (ADR 0011): SQLite in the data folder by default, PostgreSQL when configured;
    /// migrated and the JSON files of the earlier file store imported on first use.</summary>
    public static IStateStore Store(DataOptions opt, DatabaseOptions? db = null, ILogger? log = null)
    {
        db ??= new DatabaseOptions();
        if (db.Provider == DatabaseOptions.Sqlite && string.IsNullOrWhiteSpace(db.ConnectionString)) Directory.CreateDirectory(opt.Dir);
        if (db.Provider == DatabaseOptions.Sqlite && string.IsNullOrWhiteSpace(db.ConnectionString) && string.IsNullOrWhiteSpace(db.ConnectionStringFile)
            && File.Exists(Path.Combine(opt.Dir, DatabaseOptions.OldFileName)))
        {
            // the name before the rename (ADR 0020): say which file counts, never move one
            if (File.Exists(Path.Combine(opt.Dir, DatabaseOptions.FileName)))
                log?.LogWarning("{Dir} holds {File} and {OldFile}: {File} is used, {OldFile} (the name before the rename to LocalAI-Wizard) is ignored",
                    opt.Dir, DatabaseOptions.FileName, DatabaseOptions.OldFileName, DatabaseOptions.FileName, DatabaseOptions.OldFileName);
            else log?.LogInformation("Using the existing database {OldFile} in {Dir}, the name before the rename to LocalAI-Wizard; nothing is moved",
                    DatabaseOptions.OldFileName, opt.Dir);
        }
        return new Persistence.EfStateStore(Persistence.EfStateStore.Options(db.Provider, db.Connection(opt.Dir)), db.Provider,
                                            db.ImportFiles ? opt.Dir : null, log);
    }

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
