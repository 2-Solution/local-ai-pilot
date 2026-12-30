using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>A small JSON Schema validator for the keywords the protocol schemas use (type, required, properties,
/// additionalProperties, items, minItems, enum, const, minimum, maximum, minLength, pattern, oneOf, not, if/then, $ref to
/// #/$defs). Records that fail are dropped and counted - a source's data is parsed strictly as data.</summary>
internal sealed class JsonSchema
{
    readonly JsonNode root;

    public JsonSchema(JsonNode root) => this.root = root;

    public static JsonSchema Load(string resource)
    {
        using var s = typeof(JsonSchema).Assembly.GetManifestResourceStream(resource)
                      ?? throw new InvalidOperationException($"schema {resource} is not embedded");
        return new JsonSchema(JsonNode.Parse(s)!);
    }

    /// <summary>The errors of an instance (empty: valid), at most `max`.</summary>
    public IReadOnlyList<string> Validate(JsonNode? instance, int max = 10)
    {
        var errors = new List<string>();
        Check(root, instance, "$", errors, max);
        return errors;
    }

    JsonNode Resolve(JsonNode schema)
    {
        var seen = 0;
        while (schema is JsonObject o && o["$ref"] is JsonValue r && seen++ < 20)
        {
            var path = r.GetValue<string>();
            if (!path.StartsWith("#/", StringComparison.Ordinal)) throw new InvalidOperationException($"unsupported $ref {path}");
            JsonNode? n = root;
            foreach (var part in path[2..].Split('/')) n = n?[part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)];
            schema = n ?? throw new InvalidOperationException($"unresolved $ref {path}");
        }
        return schema;
    }

    static string TypeOf(JsonNode? n) => n switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v when v.TryGetValue<bool>(out _) => "boolean",
        JsonValue v when v.TryGetValue<string>(out _) => "string",
        JsonValue v when v.TryGetValue<double>(out var d) => d == Math.Floor(d) && !double.IsInfinity(d) ? "integer" : "number",
        _ => "unknown",
    };

    static bool IsType(JsonNode? n, string t)
    {
        var a = TypeOf(n);
        return a == t || (t == "number" && a == "integer");
    }

    static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    bool Valid(JsonNode schema, JsonNode? inst)
    {
        var e = new List<string>();
        Check(schema, inst, "$", e, 1);
        return e.Count == 0;
    }

    void Check(JsonNode schemaNode, JsonNode? inst, string at, List<string> errors, int max)
    {
        if (errors.Count >= max) return;
        var schema = Resolve(schemaNode);
        if (schema is JsonValue b && b.TryGetValue<bool>(out var allow)) { if (!allow) errors.Add($"{at}: not allowed"); return; }
        if (schema is not JsonObject s) return;
        if (s["type"] is { } type)
        {
            var types = type is JsonArray ta ? ta.Select(x => x!.GetValue<string>()).ToList() : [type.GetValue<string>()];
            if (!types.Any(t => IsType(inst, t))) { errors.Add($"{at}: expected {string.Join("|", types)}, got {TypeOf(inst)}"); return; }
        }
        if (s["const"] is { } c && !JsonNode.DeepEquals(c, inst)) errors.Add($"{at}: must be {c.ToJsonString()}");
        if (s["enum"] is JsonArray en && !en.Any(x => JsonNode.DeepEquals(x, inst))) errors.Add($"{at}: must be one of {en.ToJsonString()}");
        if (Num(inst) is { } d)
        {
            if (Num(s["minimum"]) is { } mn && d < mn) errors.Add($"{at}: below the minimum {mn.ToString(CultureInfo.InvariantCulture)}");
            if (Num(s["maximum"]) is { } mx && d > mx) errors.Add($"{at}: above the maximum {mx.ToString(CultureInfo.InvariantCulture)}");
        }
        if (inst is JsonValue sv && sv.TryGetValue<string>(out var str))
        {
            if (Num(s["minLength"]) is { } ml && str.Length < ml) errors.Add($"{at}: shorter than {ml}");
            if (s["pattern"] is JsonValue p && !Regex.IsMatch(str, p.GetValue<string>(), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                errors.Add($"{at}: does not match {p.GetValue<string>()}");
        }
        if (s["oneOf"] is JsonArray one)
        {
            var n = one.Count(x => Valid(x!, inst));
            if (n != 1) errors.Add($"{at}: must match exactly one alternative (matches {n})");
        }
        if (s["not"] is { } not && Valid(not, inst)) errors.Add($"{at}: matches a forbidden schema");
        if (s["if"] is { } iff && Valid(iff, inst) && s["then"] is { } then) Check(then, inst, at, errors, max);
        if (inst is JsonObject o)
        {
            foreach (var r in s["required"] as JsonArray ?? [])
                if (!o.ContainsKey(r!.GetValue<string>())) errors.Add($"{at}: '{r.GetValue<string>()}' is required");
            var props = s["properties"] as JsonObject;
            foreach (var (k, v) in o)
            {
                if (props is not null && props.TryGetPropertyValue(k, out var ps) && ps is not null) Check(ps, v, $"{at}.{k}", errors, max);
                else if (s["additionalProperties"] is { } ap)
                {
                    if (ap is JsonValue apv && apv.TryGetValue<bool>(out var ok)) { if (!ok) errors.Add($"{at}: unknown property '{k}'"); }
                    else Check(ap, v, $"{at}.{k}", errors, max);
                }
            }
        }
        if (inst is JsonArray a)
        {
            if (Num(s["minItems"]) is { } mi && a.Count < mi) errors.Add($"{at}: needs at least {mi} items");
            if (s["items"] is { } items)
                for (var i = 0; i < a.Count && errors.Count < max; i++) Check(items, a[i], $"{at}[{i}]", errors, max);
        }
    }
}

/// <summary>The protocol schemas, embedded from /spec/schemas.</summary>
internal static class ProtocolSchemas
{
    static readonly Lazy<JsonSchema> manifest = new(() => JsonSchema.Load("spec.manifest.schema.json"));
    static readonly Lazy<JsonSchema> eee = new(() => JsonSchema.Load("spec.eee.eval.schema.json"));
    static readonly Lazy<JsonSchema> catalog = new(() => JsonSchema.Load("spec.catalog-model.schema.json"));
    static readonly Lazy<JsonSchema> metadata = new(() => JsonSchema.Load("spec.model-metadata.schema.json"));
    static readonly Lazy<JsonSchema> mapping = new(() => JsonSchema.Load("spec.mapping.schema.json"));
    static readonly Lazy<JsonSchema> measurement = new(() => JsonSchema.Load("spec.measurement.schema.json"));
    static readonly Lazy<JsonSchema> capability = new(() => JsonSchema.Load("spec.capability.schema.json"));

    public static JsonSchema Manifest => manifest.Value;
    public static JsonSchema EvalRecord => eee.Value;
    public static JsonSchema CatalogModel => catalog.Value;
    public static JsonSchema ModelMetadata => metadata.Value;
    public static JsonSchema Mapping => mapping.Value;
    public static JsonSchema Measurement => measurement.Value;
    public static JsonSchema Capability => capability.Value;
}
