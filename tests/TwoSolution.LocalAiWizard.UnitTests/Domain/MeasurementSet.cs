using System.Text.Json;
using System.Text.Json.Nodes;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;
using TwoSolution.LocalAiWizard.Infrastructure;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>One recorded speed measurement with the estimate the rules give for it (ADR 0013).</summary>
public sealed record MeasuredSpeed(MeasurementEntry Entry, GalleryModel Model, ModelShape Shape, MachineTier Tier, double? Estimate)
{
    public string Hardware => $"{Entry.Hardware?.Count ?? 1}x {Entry.Hardware?.Gpu}";
    /// <summary>Estimate / measured; null when the rules give no number.</summary>
    public double? Ratio => Estimate is { } e && Entry.TokPerSec > 0 ? e / Entry.TokPerSec : null;
    public override string ToString() => $"{Entry.Model} on {Hardware}";
}

/// <summary>The recorded measurement reference set (tests/Scenarios/recorded/measurements-llamacpp.json, a document of
/// kind `measurement` with one source link and date per row): llama-bench decode speeds from the llama.cpp performance
/// discussions, each with the model's config.json, run through the real parsing, shape, memory and speed rules.</summary>
public static class MeasurementSet
{
    public const double GiB = 1.073741824;
    public static string File => FakeHttp.Repo("tests", "Scenarios", "recorded", "measurements-llamacpp.json");

    static readonly Lazy<IReadOnlyList<MeasuredSpeed>> All = new(Load);
    public static IReadOnlyList<MeasuredSpeed> Rows => All.Value;

    static IReadOnlyList<MeasuredSpeed> Load()
    {
        var doc = JsonNode.Parse(System.IO.File.ReadAllText(File))!;
        if ((string?)doc["kind"] != SourceKinds.Measurement) throw new InvalidOperationException("not a measurement document");
        var entries = doc["measurements"].Deserialize<List<MeasurementEntry>>()!;
        var models = doc["models"]!.AsObject();
        var outp = new List<MeasuredSpeed>();
        foreach (var e in entries)
        {
            var info = models[e.Model] ?? throw new InvalidOperationException("no model facts for " + e.Model);
            var repo = (string)info["repository"]!;
            var arch = Mapping.ToDomain(new RepositoryData(repo, [], null, SourceReader.ToData(HuggingFaceConnector.Architecture(info["config"])))).Architecture;
            var sizeGb = (double)info["sizeGib"]! * GiB;
            var m = new GalleryModel(e.Model, "", [], sizeGb.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "GB")
            {
                Files = [e.Model + ".gguf"], Architecture = arch, Repositories = [repo],
            };
            var count = e.Hardware?.Count ?? 1;
            var vram = e.Hardware?.VramGb ?? 24;
            var tier = MachineTier.From([.. Enumerable.Range(0, count).Select(_ => new GpuReading(vram / count * 1024, 0, e.Hardware?.Gpu ?? ""))], 128);
            var shape = Shapes.Of(m);
            var ctx = e.Ctx ?? 128;
            var footprint = Memory.Footprint(m, new ModelConfig(ContextSize: ctx), tier);
            // llama-bench ran every layer on the GPU(s) (-ngl 99): the measured placement, not the planner's 85 % budget
            var pl = footprint is { } f ? new Placement(f, 0) : null;
            var kv = Memory.KvGb(ctx, arch, shape.ActiveB);
            var est = Memory.TokensPerSecond(shape, pl, tier, Quantization.Of(m).BytesPerParam, kv);
            outp.Add(new MeasuredSpeed(e, m, shape, tier, est));
        }
        return outp;
    }
}
