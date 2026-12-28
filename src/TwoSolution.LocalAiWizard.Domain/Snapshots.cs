namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>One source's part of a snapshot: the source (with its as-of date) and its rows.</summary>
public sealed record SourceSnapshot(BenchmarkSource Source, IReadOnlyList<BenchmarkRow> Rows);

/// <summary>The result of a refresh: the sources kept or taken, and the ids of the sources whose new data the guard
/// refused.</summary>
public sealed record MergeResult(IReadOnlyList<SourceSnapshot> Sources, IReadOnlyList<string> Refused);

/// <summary>Data hygiene of the weekly snapshot (ADR 0002, concepts from llmrank): a refresh guard refuses a source's new
/// data when it lost many rows; kept rows keep their old date (a date is never advanced over kept rows); a source that
/// could not be fetched keeps its last data; models no source knows are listed for review.</summary>
public static class Snapshots
{
    /// <summary>A source's new data must keep at least this share of its previous rows.</summary>
    public const double MinKeepRatio = 0.7;
    public const int StaleAfterDays = 14;

    /// <summary>Merges a refresh into the previous snapshot; `fresh` has null for a source that failed.</summary>
    public static MergeResult Merge(IReadOnlyList<SourceSnapshot> previous, IReadOnlyDictionary<string, SourceSnapshot?> fresh)
    {
        var outp = new List<SourceSnapshot>();
        var refused = new List<string>();
        var ids = previous.Select(p => p.Source.Id).Concat(fresh.Keys).Distinct().OrderBy(i => i, StringComparer.Ordinal);
        foreach (var id in ids)
        {
            var prev = previous.FirstOrDefault(p => p.Source.Id == id);
            fresh.TryGetValue(id, out var nw);
            if (nw is null) { if (prev is not null) outp.Add(prev); continue; }
            if (prev is not null && nw.Rows.Count < MinKeepRatio * prev.Rows.Count)
            {
                refused.Add(id);
                outp.Add(prev);
                continue;
            }
            outp.Add(nw);
        }
        return new MergeResult(outp, refused);
    }

    /// <summary>The snapshot date: the newest as-of date of the sources (never newer than their data).</summary>
    public static string DateOf(IReadOnlyList<SourceSnapshot> sources, string fallback)
        => sources.Select(s => s.Source.AsOf).Where(d => !string.IsNullOrEmpty(d)).OrderByDescending(d => d, StringComparer.Ordinal).FirstOrDefault() ?? fallback;

    /// <summary>True when the snapshot is older than StaleAfterDays (or missing).</summary>
    public static bool IsStale(string? fetched, string today)
    {
        if (string.IsNullOrEmpty(fetched)) return true;
        if (!DateTime.TryParse(fetched, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var f)
            || !DateTime.TryParse(today, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t)) return true;
        return (t - f).TotalDays > StaleAfterDays;
    }

    /// <summary>The catalog models for which no benchmark of the book finds a value at any tier.</summary>
    public static IReadOnlyList<string> Unmapped(IEnumerable<GalleryModel> catalog, BenchmarkBook book)
        => [.. catalog.Where(m => !ModelReading.SpeechOnly(m.Name, m.Description))
                      .Where(m => !book.Benchmarks.Any(b => book.Lookup(b, ModelIdentity.Of(m.Name, m)) is not null))
                      .Select(m => m.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal)];
}
