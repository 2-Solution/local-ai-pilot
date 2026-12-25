using TwoSolution.LocalAiPilot.Domain;
using static TwoSolution.LocalAiPilot.Tests.Fx;
namespace TwoSolution.LocalAiPilot.Tests;
[UseCase("debug")]
public sealed class ZDebug
{
    public void TestDump()
    {
        void D(IReadOnlyList<string> cats, GalleryModel[] g)
        {
            foreach (var c in Selection.Rank(cats, g, Gpu))
                Console.WriteLine($"    {c.Name} fit={c.Fit} tier={c.Tier} est={c.Score.Estimate} final={c.Score.Final} tok={c.TokS} sf={c.Score.SpeedFactor} size={c.SizeGb}");
            Console.WriteLine("    --");
        }
        D(["programming"], [M("coder-32b", tags: CodeTags, size: "18GB"), M("coder-128b", tags: CodeTags, size: "70GB")]);
        D(["programming"], [M("chat-70b-instruct", tags: ["instruction-tuned"], size: "40GB"), M("coder-8b", tags: ["coding", "function-calling"], size: "5GB")]);
        var g = new[] { M("coder-14b", tags: CodeTags, size: "9GB"), M("moe-130b-a5b-instruct", size: "75GB", tags: ["function-calling"]), M("moe-110b-a5b-instruct", size: "65GB", tags: ["function-calling"]) };
        var (fb, _) = Selection.FallbackOf(["programming"], [], Gpu, "coder-14b", gallery: g, mainGb: 13, mainParams: 14);
        Console.WriteLine("    fb " + fb?.Name);
        var p = Plan(["programming"], g, [], Gpu, probes: new Dictionary<string, string> { ["moe-130b-a5b-instruct"] = ToolProbe.Broken });
        Console.WriteLine($"    main {p.Main?.Name} fb {p.Fallback?.Name} notes {string.Join(",", p.Notes)}");
    }
}
