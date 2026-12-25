using System.Text.Json;
using TwoSolution.LocalAiPilot.Abstractions.Contracts;
using TwoSolution.LocalAiPilot.Abstractions.Ports;

namespace TwoSolution.LocalAiPilot.Infrastructure;

/// <summary>The service's files in the data folder: state.json (0600), snapshot.json, metadata.json, findings.json;
/// every write goes to a temporary file first and is renamed into place.</summary>
internal sealed class FileStateStore(string dir) : IStateStore
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    string P(string f) => Path.Combine(dir, f);

    async Task<T?> Load<T>(string file, CancellationToken ct) where T : class
    {
        try
        {
            await using var s = File.OpenRead(P(file));
            return await JsonSerializer.DeserializeAsync<T>(s, Json, ct);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException) { return null; }
    }

    async Task Save<T>(string file, T value, CancellationToken ct, bool secret = false)
    {
        Directory.CreateDirectory(dir);
        var tmp = P(file + ".tmp");
        await using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            await JsonSerializer.SerializeAsync(s, value, Json, ct);
        if (secret && !OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, P(file), true);
    }

    public Task<StateData?> LoadStateAsync(CancellationToken ct = default) => Load<StateData>("state.json", ct);
    public Task SaveStateAsync(StateData state, CancellationToken ct = default) => Save("state.json", state, ct, true);
    public Task<SnapshotData?> LoadSnapshotAsync(CancellationToken ct = default) => Load<SnapshotData>("snapshot.json", ct);
    public Task SaveSnapshotAsync(SnapshotData snapshot, CancellationToken ct = default) => Save("snapshot.json", snapshot, ct);

    public async Task<IReadOnlyDictionary<string, RepositoryData>> LoadMetadataAsync(CancellationToken ct = default)
        => await Load<Dictionary<string, RepositoryData>>("metadata.json", ct) ?? new Dictionary<string, RepositoryData>();

    public Task SaveMetadataAsync(IReadOnlyDictionary<string, RepositoryData> metadata, CancellationToken ct = default) => Save("metadata.json", metadata, ct);
    public Task<FindingsData?> LoadFindingsAsync(CancellationToken ct = default) => Load<FindingsData>("findings.json", ct);
    public Task SaveFindingsAsync(FindingsData findings, CancellationToken ct = default) => Save("findings.json", findings, ct);
}

/// <summary>The override table from a JSON object file {"catalog-name": "owner/repo or benchmark model"}.</summary>
internal sealed class FileOverrideTable : IOverrideTable
{
    public FileOverrideTable(params string?[] files)
    {
        foreach (var f in files)
        {
            if (string.IsNullOrWhiteSpace(f) || !File.Exists(f)) continue;
            try
            {
                Overrides = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f))?
                    .Where(k => !k.Key.StartsWith('_')).ToDictionary(k => k.Key, k => k.Value) ?? [];
                return;
            }
            catch (JsonException) { /* the next file */ }
        }
    }

    public IReadOnlyDictionary<string, string> Overrides { get; } = new Dictionary<string, string>();
}

internal sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

internal sealed class RandomIds : IIdGenerator
{
    public string NewId() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4));
}
