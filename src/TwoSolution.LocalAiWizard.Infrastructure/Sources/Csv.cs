using System.Globalization;
using System.Text;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>A small RFC 4180 CSV reader (quoted fields, doubled quotes, line breaks inside quotes).</summary>
internal static class Csv
{
    public static List<Dictionary<string, string>> Read(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else field.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"': quoted = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; break;
                default: field.Append(ch); break;
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        if (rows.Count == 0) return [];
        var head = rows[0].Select(h => h.Trim().TrimStart('\uFEFF')).ToList();
        return [.. rows.Skip(1).Where(r => r.Any(x => x != "")).Select(r =>
            head.Select((h, i) => (h, v: i < r.Count ? r[i].Trim() : "")).GroupBy(x => x.h).ToDictionary(g => g.Key, g => g.First().v))];
    }

    public static double? Num(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimEnd('%');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }

    public static string Get(Dictionary<string, string> r, params string[] keys)
    {
        foreach (var k in keys) if (r.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        return "";
    }
}

internal static class Http
{
    public static string Date(string? s) => string.IsNullOrWhiteSpace(s) ? "" : s.Trim()[..Math.Min(10, s.Trim().Length)];
}

