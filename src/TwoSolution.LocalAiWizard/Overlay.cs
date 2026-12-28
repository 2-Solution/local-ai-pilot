using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;

namespace TwoSolution.LocalAiWizard;

/// <summary>The overlay folder: every *.json file in it (alphabetical order, a later file wins) is one more config
/// layer above appsettings and below the environment variables. Sources is a dictionary keyed by id, so an overlay
/// entry with the same id overrides, "Enabled": false disables a built-in, a new id adds a source. The folder is watched:
/// a change reloads the options without a restart.</summary>
public sealed class OverlayConfigurationSource(string dir) : IConfigurationSource
{
    public string Dir => dir;
    public IConfigurationProvider Build(IConfigurationBuilder builder) => new OverlayConfigurationProvider(dir);
}

public sealed class OverlayConfigurationProvider : ConfigurationProvider, IDisposable
{
    readonly string dir;
    readonly FileSystemWatcher? watcher;
    Timer? debounce;

    public OverlayConfigurationProvider(string dir)
    {
        this.dir = dir;
        if (!Directory.Exists(dir)) return;
        watcher = new FileSystemWatcher(dir, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
        FileSystemEventHandler changed = (_, _) => Debounce();
        watcher.Changed += changed;
        watcher.Created += changed;
        watcher.Deleted += changed;
        watcher.Renamed += (_, _) => Debounce();
    }

    void Debounce()
    {
        debounce?.Dispose();
        debounce = new Timer(_ => { Load(); OnReload(); }, null, TimeSpan.FromMilliseconds(500), Timeout.InfiniteTimeSpan);
    }

    /// <summary>The files, read with the JSON provider each; a file that cannot be parsed is skipped (the others stay).</summary>
    public override void Load()
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(dir))
            foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                try
                {
                    var c = new ConfigurationBuilder().AddJsonFile(file, optional: true, reloadOnChange: false).Build();
                    foreach (var (k, v) in c.AsEnumerable()) if (v is not null) data[k] = v;
                }
                catch (Exception e) when (e is FormatException or InvalidDataException or IOException or System.Text.Json.JsonException)
                {
                    Console.Error.WriteLine($"overlay file {Path.GetFileName(file)} skipped: {e.Message}");
                }
            }
        Data = data;
    }

    public void Dispose()
    {
        watcher?.Dispose();
        debounce?.Dispose();
    }
}
