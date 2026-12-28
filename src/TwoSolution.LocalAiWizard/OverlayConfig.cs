using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace TwoSolution.LocalAiWizard;

/// <summary>The configuration layers a consumer of the library builds itself: appsettings.json &lt;
/// appsettings.{Environment}.json &lt; the overlay folder (SourceSettings:OverlayDir, *.json) &lt; environment
/// variables &lt; command line.</summary>
public static class OverlayConfiguration
{
    /// <summary>Inserts the overlay folder after the last JSON file and before the environment variables.</summary>
    public static void AddOverlay(IConfigurationBuilder b)
    {
        var dir = b.Build()["SourceSettings:OverlayDir"];
        if (string.IsNullOrWhiteSpace(dir)) return;
        var lastJson = -1;
        for (var i = 0; i < b.Sources.Count; i++) if (b.Sources[i] is JsonConfigurationSource) lastJson = i;
        var env = -1;
        for (var i = lastJson + 1; i < b.Sources.Count; i++) if (b.Sources[i] is EnvironmentVariablesConfigurationSource) { env = i; break; }
        var at = env >= 0 ? env : lastJson + 1;
        b.Sources.Insert(Math.Clamp(at, 0, b.Sources.Count), new OverlayConfigurationSource(dir));
    }
}
