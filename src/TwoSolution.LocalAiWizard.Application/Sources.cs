using System.Globalization;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>Reads the sources by kind through the Source Protocol v1 and turns the documents into what the domain
/// needs: the catalog, the metadata of a repository, the aliases, the benchmark rows (from Every Eval Ever records).
/// Each source is read on its own; a failing source never breaks the others.</summary>
internal static class SourceReader
{
    /// <summary>The enabled sources that deliver a kind: built-ins by their known kinds, external sources by their
    /// manifest (a source whose manifest cannot be read is skipped).</summary>
    public static async Task<IReadOnlyList<ConfiguredSource>> EnabledAsync(ISourceRegistry r, string kind, CancellationToken ct)
    {
        var outp = new List<ConfiguredSource>();
        foreach (var s in r.Sources.Where(s => s.Enabled))
            if ((await KindsAsync(s, ct)).Contains(kind)) outp.Add(s);
        return outp;
    }

    public static async Task<IReadOnlyList<string>> KindsAsync(ConfiguredSource s, CancellationToken ct)
    {
        if (s.Kinds.Count > 0) return s.Kinds;
        try { return (await s.Source.ManifestAsync(ct)).Kinds; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return []; }
    }

    /// <summary>The capability evidence of the enabled capability sources, by model key (a failing source is skipped;
    /// the built-in catalog's own capabilities are derived from its entries in the domain, not read here).</summary>
    public static async Task<IReadOnlyDictionary<string, List<CapabilityEvidence>>> CapabilitiesAsync(ISourceRegistry r, CancellationToken ct)
    {
        var outp = new Dictionary<string, List<CapabilityEvidence>>(StringComparer.Ordinal);
        foreach (var s in await EnabledAsync(r, SourceKinds.Capability, ct))
        {
            if (s.BuiltIn && s.Kinds.Contains(SourceKinds.Catalog)) continue;
            try
            {
                var origin = (await s.Source.ManifestAsync(ct)).Origin;
                foreach (var c in (await s.Source.CapabilitiesAsync(ct)).Items)
                {
                    var k = ModelKey.Normalize(c.Model);
                    if (k == "") continue;
                    if (!outp.TryGetValue(k, out var l)) outp[k] = l = [];
                    var o = c.Origin ?? origin;
                    l.Add(new CapabilityEvidence(c.Capability, c.Value, o == SourceOrigins.Own ? SourceOrigins.Community : o, c.Evidence ?? s.Id, c.SourceUrl));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { /* a broken source never breaks the others */ }
        }
        return outp;
    }

    /// <summary>The capabilities a catalog's entries show (gallery tags curated, config, description vendor, name
    /// heuristic), served under /sources/{id}/capabilities.</summary>
    public static IReadOnlyList<CapabilityEntry> CatalogCapabilities(IEnumerable<CatalogModel> models, Weights w)
        => [.. models.SelectMany(m => Capabilities.Of(Mapping.ToDomain(ToEntry(m)), w)
                     .Select(e => new CapabilityEntry(m.Id, e.Ability, e.Value, e.Origin == Capabilities.Heuristic ? SourceOrigins.Vendor : e.Origin, e.Evidence, e.Url ?? m.SourceUrl)))];

    /// <summary>The catalog: the models of every enabled catalog source (first one wins on a duplicate id).</summary>
    public static async Task<CatalogResult> CatalogAsync(WizardPorts ports, CancellationToken ct)
    {
        var sources = (await EnabledAsync(ports.Sources, SourceKinds.Catalog, ct)).ToList();
        if (sources.Count == 0) return new CatalogResult("none", false, false, "no catalog source enabled", [], null);
        var entries = new List<CatalogEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var errors = new List<string>();
        var connected = false;
        foreach (var s in sources)
        {
            try
            {
                var doc = await s.Source.ModelsAsync(ct);
                connected = true;
                foreach (var m in doc.Items)
                    if (seen.Add(m.Id)) entries.Add(ToEntry(m));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { errors.Add(e.Message); }
        }
        return new CatalogResult(string.Join(",", sources.Select(s => s.Id)), true, connected,
                                 connected ? null : errors.FirstOrDefault() ?? "catalog not connected", entries,
                                 connected ? Loader.Now(ports.Clock) : null);
    }

    public static CatalogEntry ToEntry(CatalogModel m)
    {
        var urls = (m.Urls ?? []).ToList();
        if (m.SourceUrl is { } su && !urls.Contains(su)) urls.Add(su);
        if (m.BaseModel is { } bm && urls.Count == 0) urls.Add("https://huggingface.co/" + bm);
        var tags = (m.Tags ?? []).ToList();
        return new CatalogEntry(m.Id, m.Description ?? m.Name ?? "", tags,
            m.SizeBytes is { } b ? (b / 1e9).ToString("0.#", CultureInfo.InvariantCulture) + "GB" : "", urls, m.Files ?? [],
            m.License, m.ContextLength, m.Backend);
    }

    public static CatalogModel ToModel(CatalogEntry e)
    {
        long? bytes = null;
        var size = (e.Size ?? "").Trim().ToUpperInvariant();
        foreach (var (unit, f) in new[] { ("GB", 1e9), ("MB", 1e6), ("TB", 1e12) })
            if (size.EndsWith(unit, StringComparison.Ordinal) && double.TryParse(size[..^unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            { bytes = (long)(v * f); break; }
        var p = ModelReading.SizeParams(e.Name, e.Description);
        var act = ModelReading.ActiveOf(new GalleryModel(e.Name, e.Description ?? "", [.. e.Tags ?? []], "") { Files = [.. e.Files ?? []] }, p, e.Name);
        var quant = Quantization.Detect(e.Name, e.Files)?.Label;
        return new CatalogModel(e.Name, e.Name, Loader.HuggingFaceRepo(e.Urls.FirstOrDefault()), p, act, quant, bytes, e.ContextSize, e.License,
                                e.Tags, e.Name, e.Urls.FirstOrDefault(), e.Description, e.Urls, e.Files, e.Backend);
    }

    /// <summary>The metadata of a repository from the first enabled metadata source that knows it.</summary>
    public static async Task<RepositoryData?> MetadataAsync(WizardPorts ports, string repository, CancellationToken ct)
    {
        foreach (var s in await EnabledAsync(ports.Sources, SourceKinds.Metadata, ct))
        {
            var m = await s.Source.ModelAsync(repository, ct);
            if (m is null) continue;
            var bases = (m.BaseModels ?? []).Select(b => new BaseModelData(b.Id, b.Relation ?? "")).ToList();
            if (m.BaseModel is { } bm && !bases.Any(b => string.Equals(b.Repository, bm, StringComparison.OrdinalIgnoreCase))) bases.Add(new BaseModelData(bm, ""));
            return new RepositoryData(m.Id, bases, m.ReleaseDate, ToData(m.Architecture));
        }
        return null;
    }

    /// <summary>A metadata source's architecture as the port's record.</summary>
    internal static ArchitectureData? ToData(ArchitectureInfo? a)
        => a is null ? null : new ArchitectureData(a.Layers, a.KvHeads, a.HeadDim, a.SlidingWindow, a.SlidingShare ?? 0, a.Experts, a.ActiveExperts,
            a.Dims is { } d ? new DimsData(d.HiddenSize, d.IntermediateSize, d.MoeIntermediateSize, d.SharedIntermediateSize, d.VocabSize,
                                           d.KvLoraRank, d.QkRopeHeadDim, d.MtpLayers, d.DenseLayers, d.ModelType, d.TotalLayers) : null);

    /// <summary>The aliases of every enabled mapping source (a failing one is skipped).</summary>
    public static async Task<ReferenceData> ReferencesAsync(ISourceRegistry r, CancellationToken ct)
    {
        var aliases = new List<(string, string)>();
        foreach (var s in await EnabledAsync(r, SourceKinds.Mapping, ct))
        {
            try { aliases.AddRange((await s.Source.MappingsAsync(ct)).Items.Select(a => (a.Name, a.CanonicalId))); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { /* a broken mapping source never breaks the others */ }
        }
        return new ReferenceData(aliases, []);
    }

    static string? DateOf(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var epoch) && epoch > 1e8)
            return DateTimeOffset.FromUnixTimeSeconds((long)epoch).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    /// <summary>The benchmark rows of Every Eval Ever records: the benchmark id is the evaluation name as an id
    /// ('SWE-bench Verified' -> swe_bench_verified); a bounded score becomes the percent of its maximum, a
    /// lower-is-better score is turned around; first-party results count as vendor-reported.</summary>
    public static IReadOnlyList<BenchmarkRowData> RowsOf(string sourceId, IEnumerable<EeeRecord> records)
    {
        var rows = new List<BenchmarkRowData>();
        foreach (var rec in records)
        {
            var model = string.IsNullOrWhiteSpace(rec.ModelInfo.Id) ? rec.ModelInfo.Name : rec.ModelInfo.Id;
            var vendor = rec.SourceMetadata.EvaluatorRelationship == "first_party";
            foreach (var r in rec.EvaluationResults)
            {
                var id = BenchmarkCatalog.IdOf(r.EvaluationName);
                if (id == "" || !double.IsFinite(r.ScoreDetails.Score)) continue;
                var mc = r.MetricConfig;
                var v = r.ScoreDetails.Score;
                var max = mc.MaxScore is { } mx && double.IsFinite(mx) && mx > 0 ? mx : (double?)null;
                var min = mc.MinScore is { } mn && double.IsFinite(mn) ? mn : 0;
                if (max is { } m && m > min) v = (v - min) / (m - min) * 100;
                if (mc.LowerIsBetter) v = max is not null ? 100 - v : -v;
                var url = r.ScoreDetails.Details?.GetValueOrDefault("source_url") ?? r.SourceUrl ?? r.SourceData.Url?.FirstOrDefault() ?? "";
                var date = DateOf(r.EvaluationTimestamp) ?? DateOf(rec.EvaluationTimestamp) ?? DateOf(rec.RetrievedTimestamp) ?? "";
                var variant = r.ScoreDetails.Details?.GetValueOrDefault("variant") ?? rec.ModelInfo.Name;
                rows.Add(new BenchmarkRowData(sourceId, id, model, Math.Round(v, 4), url, date, vendor, variant));
            }
        }
        return rows;
    }

    /// <summary>The snapshot entry of a source: identity from the manifest, the date of its data (the newest row date
    /// not after today, else the manifest's updated date, else today).</summary>
    public static SourceInfo InfoOf(SourceManifest m, ConfiguredSource cs, IReadOnlyList<BenchmarkRowData> rows, string today)
    {
        var dates = rows.Select(r => r.Date).Where(d => d != "" && string.CompareOrdinal(d, today) <= 0).ToList();
        var asOf = dates.Count > 0 ? dates.Max(StringComparer.Ordinal)! : DateOf(m.Updated) ?? today;
        return new SourceInfo(cs.Id, m.Name, m.Homepage ?? cs.Url ?? "", m.License, asOf, m.Frozen == true, null, m.Origin, cs.Weight, m.Attribution);
    }
}
