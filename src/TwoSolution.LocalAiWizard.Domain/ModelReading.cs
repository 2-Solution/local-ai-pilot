using System.Globalization;
using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>What a gallery entry says about a model: size, active parameters, abilities, quality
/// tier, generation, context. The gallery carries no benchmarks; these readings are the heuristic that fills in where
/// no benchmark source knows a model. Only numbers and ids are read from the texts.</summary>
public static class ModelReading
{
    static readonly System.Text.RegularExpressions.Regex FullPrecisionName = new(@"(?:^|[-_:.])(?:vllm|transformers|sglang)(?:$|[-_:.])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>True when the catalog entry's name marks a full-precision backend (gallery entries such as 'granite-4.2-8b:vllm').</summary>
    public static bool FullPrecisionBackend(string? name) => FullPrecisionName.IsMatch(name ?? "");

    /// <summary>True when the entry runs on vLLM (its config's backend, else its name): sized by gpu_memory_utilization,
    /// GPU only (no RAM spill, no context or KV reduction).</summary>
    public static bool Vllm(GalleryModel m, string? backend)
        => (backend ?? "").Contains("vllm", StringComparison.OrdinalIgnoreCase) || (m.Name ?? "").Contains("vllm", StringComparison.OrdinalIgnoreCase);

    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Abilities a model shows by name (first pattern) or description (second).</summary>
    public static readonly IReadOnlyList<(string Ability, Regex Name, Regex Description)> AbilityWords =
    [
        ("code", new(@"code|coder|codestral|devstral|starcoder", I), new(@"\bcode\b|coding|programming|tool[- ]calling|tool use", I)),
        ("reasoning", new(@"reason|r1\b|qwq|deepseek-r|thinking|distill", I), new(@"reasoning", I)),
        ("long", new(@"long|context", I), new(@"\d{4,}k context|long[- ]context|\d{5,} context", I)),
        ("translate", new(@"translat|nllb", I), new(@"translat|multilingual", I)),
        ("creative", new(@"creative|writer|story|novel", I), new(@"creative|writing", I)),
        ("tools", new(@"tool|function|hermes|functionary", I), new(@"function calling|tool", I)),
    ];

    /// <summary>LocalAI's own tags per ability.</summary>
    public static readonly IReadOnlyList<(string Ability, IReadOnlySet<string> Tags)> AbilityPatterns =
    [
        ("code", new HashSet<string> { "coding", "code", "function-calling", "tools", "tool-calling", "tool-use", "agent", "agentic" }),
        ("reasoning", new HashSet<string> { "reasoning", "thinking", "math", "distilled" }),
        ("long", new HashSet<string> { "long-context" }),
        ("translate", new HashSet<string> { "translation", "multilingual" }),
        ("creative", new HashSet<string> { "creative-writing", "roleplay" }),
        ("tools", new HashSet<string> { "tools", "tool-calling", "function-calling", "tool-use", "agent", "agentic" }),
    ];

    static readonly IReadOnlySet<string> AllAbilityTags = new HashSet<string>(AbilityPatterns.SelectMany(p => p.Tags));
    static readonly IReadOnlySet<string> ChatTags = new HashSet<string> { "instruction-tuned", "chat", "assistant", "instruct" };
    public static readonly IReadOnlySet<string> MergeTags = new HashSet<string> { "merge", "merged", "frankenmerge" };

    static readonly Regex Speech = new(@"whisper|speaches|tts|stt|speech|voice|audio|embed|rerank|vision|ocr|clip|sd-|flux|diffus|image", I);
    static readonly Regex PlainBad = new(@"uncensored|heretic|abliterated|obliterated|genesis|dflash|qwopus|agentworld", I);
    /// <summary>A 1- or 2-bit quantization (IQ1_M, IQ2_XS, Q2_K, ...): the size stays, much of the quality goes.</summary>
    public static readonly Regex LowQuant = new(@"(?:^|[-_.])(?:i?q1|iq2|q2)(?:_[a-z0-9]+)?(?:[-_.]|$)", I);
    /// <summary>A 3-bit quantization (Q3_K_M, IQ3_XS, ...): a small loss.</summary>
    public static readonly Regex Quant3 = new(@"(?:^|[-_.])(?:i?q3)(?:_[a-z0-9]+)?(?:[-_.]|$)", I);
    static readonly Regex Gen = new(@"^([a-z][a-z0-9]*?) ?-? ?v?(\d+)(?:[.-](\d+))?(?![\w.])", I);
    static readonly Regex Param = new(@"(?<![\w.])(\d+(?:\.\d+)?)\s*[bB](?![a-z0-9])", RegexOptions.CultureInvariant);
    static readonly Regex Num = new(@"(\d+(?:\.\d+)?)", RegexOptions.CultureInvariant);
    static readonly Regex Digits = new(@"[\d.]+", RegexOptions.CultureInvariant);
    static readonly Regex DescSize = new(@"(\d+(?:\.\d+)?)\s*GB\b(?=[^.\n]{0,40}?\b(?:to download|download|artifact|gguf|file|weights)\b)", I);
    static readonly Regex ActiveName = new(@"[-\s]A(\d+(?:\.\d+)?)B", I);
    /// <summary>The share of a MoE's parameters every token reads besides the routed experts (attention, shared
    /// experts, embeddings) - a deliberately high guess, so the speed is not overrated.</summary>
    public const double MoeSharedShare = 0.1;
    static readonly Regex TotalActiveDesc = new(@"\b\d+(?:\.\d+)?B-A(\d+(?:\.\d+)?)B\b", I);
    static readonly Regex ActiveDesc = new(@"(\d+(?:\.\d+)?)\s*B[- ]?(?:parameters?\s+)?(?:active|activated)\b", I);
    static readonly Regex CtxUnit = new(@"(\d+(?:\.\d+)?)\s*([kKmM])\b[^.\n]{0,20}?context", I);
    static readonly Regex CtxNum = new(@"(?:context(?: window| length)?(?: of)?\s*(\d{4,7})\b|(\d{5,7})\s*(?:tokens?\s*(?:of\s*)?)?context)", I);
    static readonly Regex ChatName = new(@"[-.](instruct|assistant|chat)$", I);
    static readonly Regex Moe = new(@"mixture[- ]of[- ]experts", I);

    /// <summary>What the maker claims (+2) or admits (-1) on the model card.</summary>
    public static readonly IReadOnlyList<(int Delta, IReadOnlyList<string> Words)> QualityWords =
    [
        (2, ["state-of-the-art", "state of the art", "sota", "outperforms", "surpasses", "beats", "top-performing", "top performing", "most capable"]),
        (-1, ["base model", "pretrained", "pre-trained", "not instruction", "no chat", "unfinetuned", "un-finetuned", "raw model", "uncensored", "heretic", "abliterated"]),
    ];

    public const double BytesPerParam = 0.55;   // ~4.5 bit per weight (Q4_K_M and alike)

    static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

    public static IReadOnlySet<string> TagSet(GalleryModel m) => new HashSet<string>(m.Tags.Select(t => t.ToLowerInvariant()));

    /// <summary>Parameter count in billions from a name ('Qwen3-30B-A3B' -> 30); an installed model is read from its
    /// description too. Null when unknown.</summary>
    public static int? SizeParams(string? name, string? description = "")
    {
        var best = 0;
        foreach (Match m in Param.Matches(name ?? "")) { var v = D(m.Groups[1].Value); if (v >= 0.5 && v <= 1000) best = Math.Max(best, (int)v); }
        if (best == 0 && !string.IsNullOrEmpty(description))
            foreach (Match m in Param.Matches(description)) { var v = D(m.Groups[1].Value); if (v >= 1 && v <= 1000) best = Math.Max(best, (int)v); }
        return best == 0 ? null : best;
    }

    /// <summary>The gallery's own size field in GB ('20066211072B' -> 18.7, '9.3GB', '327MB'); null without one.</summary>
    public static double? SizeBytes(GalleryModel m)
    {
        var s = (m.Size ?? "").Trim().ToUpperInvariant().Replace(" ", "");
        var mm = Num.Match(s);
        if (!mm.Success) return null;
        var v = D(mm.Groups[1].Value);
        if (v == 0) return null;
        var u = Digits.Replace(s, "");
        if (u.StartsWith("TB", StringComparison.Ordinal)) return Num1(v * 1024);
        if (u.StartsWith("GB", StringComparison.Ordinal)) return Num1(v);
        if (u.StartsWith("MB", StringComparison.Ordinal)) return Num1(v / 1024);
        if (u.EndsWith('B')) return Num1(v / Math.Pow(1024, 3));
        return null;
    }

    /// <summary>The download size the model card names ('about 67 GB to download'), or null.</summary>
    public static double? SizeDescription(GalleryModel m)
    {
        var mm = DescSize.Match(m.Description ?? "");
        return mm.Success ? D(mm.Groups[1].Value) : null;
    }

    /// <summary>Active parameters of a MoE from the name ('-A3B') or the card, read after the model's own total.</summary>
    public static double? ActiveParams(string? name, string? description = "", double? total = null)
    {
        var m = ActiveName.Match(name ?? "");
        if (m.Success) return D(m.Groups[1].Value);
        var desc = description ?? "";
        var start = 0;
        if (total is { } t && t > 0)
        {
            var tm = Regex.Match(desc, $@"(?<![\d.]){(int)t}\s*B\b", I);
            if (tm.Success) start = tm.Index;
        }
        var a = ActiveDesc.Match(desc, start);
        if (!a.Success) a = ActiveDesc.Match(desc);
        if (!a.Success) a = TotalActiveDesc.Match(desc);              // '26B-A4B' in the card
        return a.Success ? D(a.Groups[1].Value) : null;
    }

    /// <summary>Active parameters of a MoE catalog entry (null for a dense model or when unknown): name and card, the
    /// config's dimensions or expert ratio, a lineage repository's name (ADR 0013, Shapes).</summary>
    public static double? ActiveOf(GalleryModel m, double? total = null, string? name = null)
        => Shapes.Of(m, total, name) is { IsMoe: true } s ? s.ActiveB : null;

    /// <summary>Active parameters a repository of the lineage names ('Qwen/Qwen3-30B-A3B' behind a fine-tune).</summary>
    public static double? ActiveFromLineage(GalleryModel m)
    {
        foreach (var repo in m.Lineage.Select(l => l.Repository).Concat(m.Repositories ?? []))
        {
            var r = ActiveName.Match(repo.Split('/')[^1]);
            if (r.Success) return D(r.Groups[1].Value);
        }
        return null;
    }

    /// <summary>A mixture of experts: the model config decides when known (a "moe" tag on a dense model is a catalog
    /// slip, scenario comparison ADR 0009), else the tag or the card.</summary>
    public static bool LooksLikeMoe(GalleryModel m)
        => m.Architecture?.Experts is { } e ? e > 0 : TagSet(m).Contains("moe") || Moe.IsMatch(m.Description ?? "");

    public static IReadOnlySet<string> AbilityTags(IReadOnlySet<string> tags)
        => new HashSet<string>(AbilityPatterns.Where(p => p.Tags.Overlaps(tags)).Select(p => p.Ability));

    public static IReadOnlySet<string> AbilitiesName(string? name, string? description = "")
    {
        var t = (name ?? "").ToLowerInvariant() + " " + (description ?? "");
        return new HashSet<string>(AbilityWords.Where(a => a.Name.IsMatch(t) || a.Description.IsMatch(t)).Select(a => a.Ability));
    }

    /// <summary>The abilities a model shows: LocalAI's tags first, name/description as a backstop, else 'chat'.</summary>
    public static IReadOnlySet<string> Abilities(GalleryModel m)
    {
        var has = AbilityTags(TagSet(m));
        if (has.Count > 0) return has;
        has = AbilitiesName(m.Name, m.Description);
        return has.Count > 0 ? has : new HashSet<string> { UseCaseCatalog.General };
    }

    public static IReadOnlyList<string> Sorted(IEnumerable<string> s) => [.. s.OrderBy(a => a, StringComparer.Ordinal)];

    /// <summary>No language model for chat (speech, image, embedding, reranker).</summary>
    public static bool SpeechOnly(string? name, string? description = "") => Speech.IsMatch((name ?? "") + " " + (description ?? ""));

    /// <summary>What positively shows that a model is no fit for chat use cases, or "" (unknown is not unfit).</summary>
    public static string UnfitReason(GalleryModel m)
    {
        string name = m.Name ?? "", desc = m.Description ?? "";
        if (SpeechOnly(name, desc)) return "speech, image or embedding model";
        if (LowQuant.IsMatch(name)) return "1-2 bit quantization";
        if (TagSet(m).Overlaps(MergeTags)) return "a merge of fine-tunes";
        var pb = PlainBad.Match(name);
        if (pb.Success) return "name: " + pb.Value;
        var low = desc.ToLowerInvariant();
        var w = QualityWords.First(q => q.Delta < 0).Words.FirstOrDefault(low.Contains);
        return w is null ? "" : "model card says: " + w;
    }

    /// <summary>The gallery's tags show no ability and nothing shows the model is unfit.</summary>
    public static bool AbilitiesUnknown(GalleryModel m) => AbilityTags(TagSet(m)).Count == 0 && UnfitReason(m) == "";

    /// <summary>(score, note): the model card's claims and the name's markers.</summary>
    public static (int Score, string Note) QualityScore(GalleryModel m)
    {
        var name = m.Name ?? "";
        var desc = (m.Description ?? "").ToLowerInvariant();
        int score = 0; var note = "";
        foreach (var (delta, words) in QualityWords)
            foreach (var w in words)
                if (desc.Contains(w)) { score += delta; note = delta > 0 ? "model card: " + w : "model card says: " + w; break; }
        var pb = PlainBad.Match(name);
        if (pb.Success) { score -= 1; if (note == "") note = "name: " + pb.Value; }
        if (LowQuant.IsMatch(name)) { score -= 2; note = "name: 1-2 bit quantization"; }
        if (TagSet(m).Overlaps(MergeTags)) { score -= 1; if (note == "") note = "a merge of fine-tunes"; }
        return (score, note);
    }

    public static bool ChatSignal(string name, IReadOnlySet<string> tags) => tags.Overlaps(ChatTags) || ChatName.IsMatch(name);

    /// <summary>The quality signal of a fallback candidate: card claims, a chat signal, an ability, or nothing (-1).</summary>
    public static (int Score, string Note) FallbackQuality(GalleryModel m)
    {
        var (score, note) = QualityScore(m);
        if (score != 0) return (score, note);
        var tags = TagSet(m);
        if (ChatSignal(m.Name ?? "", tags)) return (0, "chat signal");
        if (!IsOnlyGeneral(Abilities(m)) || tags.Overlaps(AllAbilityTags)) return (0, "ability shows");
        return (-1, "nothing shows");
    }

    static bool IsOnlyGeneral(IReadOnlySet<string> a) => a.Count == 1 && a.Contains(UseCaseCatalog.General);

    /// <summary>'chat' (instruction-tuned), 'ability' (shows one) or 'plain' (shows nothing).</summary>
    public static string QualityTier(GalleryModel m)
    {
        var name = m.Name ?? "";
        var tags = TagSet(m);
        if (LowQuant.IsMatch(name) || tags.Overlaps(MergeTags)) return "plain";
        if (tags.Overlaps(ChatTags)) return "chat";
        if (ChatName.IsMatch(name)) return "chat";
        if (!IsOnlyGeneral(Abilities(m)) || tags.Overlaps(AllAbilityTags)) return "ability";
        return "plain";
    }

    public static readonly IReadOnlyDictionary<string, int> QualityOrder = new Dictionary<string, int> { ["chat"] = 3, ["ability"] = 2, ["plain"] = 1 };

    /// <summary>Family and version from the name ('glm-4.5-air' -> ('glm', [4, 5])); ("", null) when none shows.</summary>
    public static (string Family, IReadOnlyList<int>? Version) Generation(string? name)
    {
        var m = Gen.Match((name ?? "").Trim());
        if (!m.Success) return ("", null);
        var fam = m.Groups[1].Value.ToLowerInvariant().TrimEnd('-', '.');
        var ver = new List<int>();
        for (var g = 2; g <= 3; g++) if (m.Groups[g].Success && m.Groups[g].Value != "") ver.Add(int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture));
        return (fam, ver.Count > 0 ? ver : null);
    }

    public static double VersionNumber(IReadOnlyList<int>? v) => v is null || v.Count == 0 ? 0 : v[0] + (v.Count > 1 ? v[1] / 100.0 : 0);

    public static int CompareVersions(IReadOnlyList<int> a, IReadOnlyList<int> b)
    {
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Count.CompareTo(b.Count);
    }

    /// <summary>The context length the model card names ('128k context', '262144 tokens of context'), or null.</summary>
    public static int? ContextLength(GalleryModel m)
    {
        var d = m.Description ?? "";
        var mm = CtxUnit.Match(d);
        if (mm.Success) return (int)(D(mm.Groups[1].Value) * (mm.Groups[2].Value.Equals("k", StringComparison.OrdinalIgnoreCase) ? 1024 : 1024 * 1024));
        mm = CtxNum.Match(d);
        if (!mm.Success) return null;
        return int.Parse(mm.Groups[1].Success && mm.Groups[1].Value != "" ? mm.Groups[1].Value : mm.Groups[2].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>The quantization bits a name shows: 2 for 1-2 bit, 3 for 3 bit, null otherwise (4 bit or more, or unknown).</summary>
    public static int? QuantBits(string? name)
    {
        if (LowQuant.IsMatch(name ?? "")) return 2;
        if (Quant3.IsMatch(name ?? "")) return 3;
        return null;
    }

    /// <summary>True when two LocalAI names are the same model: equal, or one is the other with a suffix.</summary>
    public static bool SameModel(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        return a == b || (a.Length >= 4 && b.Length >= 4 && (a.StartsWith(b + "-", StringComparison.Ordinal) || b.StartsWith(a + "-", StringComparison.Ordinal)));
    }

    internal static double Num1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);
}
