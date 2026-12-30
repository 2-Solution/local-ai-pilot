using System.Text.Json.Serialization;

namespace TwoSolution.LocalAiWizard.Abstractions.Protocol;

// benchmark: GET {base}/results -> a JSON array of evaluation records in the Every Eval Ever schema
// (https://github.com/evaleval/every_eval_ever, eval.schema.json 0.2.x/0.3.x, MIT). Only the fields LocalAI-Wizard reads
// or writes are modelled; a per-result link to the model's entry goes to score_details.details.source_url (or a
// result-level "sourceUrl").

public sealed record EeeSourceMetadata(
    [property: JsonPropertyName("source_name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceName,
    [property: JsonPropertyName("source_type")] string SourceType,
    [property: JsonPropertyName("source_organization_name")] string SourceOrganizationName,
    [property: JsonPropertyName("evaluator_relationship")] string EvaluatorRelationship,
    [property: JsonPropertyName("source_organization_url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceOrganizationUrl = null,
    [property: JsonPropertyName("additional_details"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? AdditionalDetails = null);

public sealed record EeeModelInfo(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("additional_details"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string> AdditionalDetails,
    [property: JsonPropertyName("developer"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Developer = null);

public sealed record EeeLibrary(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version);

public sealed record EeeSourceData(
    [property: JsonPropertyName("dataset_name")] string DatasetName,
    [property: JsonPropertyName("source_type")] string SourceType,
    [property: JsonPropertyName("url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Url = null,
    [property: JsonPropertyName("hf_repo"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HfRepo = null);

public sealed record EeeMetricConfig(
    [property: JsonPropertyName("lower_is_better")] bool LowerIsBetter,
    [property: JsonPropertyName("evaluation_description"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EvaluationDescription = null,
    [property: JsonPropertyName("metric_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MetricId = null,
    [property: JsonPropertyName("metric_name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MetricName = null,
    [property: JsonPropertyName("metric_unit"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MetricUnit = null,
    [property: JsonPropertyName("score_type"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScoreType = null,
    [property: JsonPropertyName("min_score"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonConverter(typeof(BoundConverter))] double? MinScore = null,
    [property: JsonPropertyName("max_score"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull), JsonConverter(typeof(BoundConverter))] double? MaxScore = null);

/// <summary>min_score/max_score: a number, "Infinity"/"-Infinity" (unbounded: read as null) or null.</summary>
public sealed class BoundConverter : JsonConverter<double?>
{
    public override double? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        => reader.TokenType switch
        {
            System.Text.Json.JsonTokenType.Number => reader.GetDouble(),
            System.Text.Json.JsonTokenType.String => null,
            System.Text.Json.JsonTokenType.Null => null,
            _ => throw new System.Text.Json.JsonException("min_score/max_score must be a number, \"Infinity\", \"-Infinity\" or null"),
        };

    public override void Write(System.Text.Json.Utf8JsonWriter writer, double? value, System.Text.Json.JsonSerializerOptions options)
    {
        if (value is { } v) writer.WriteNumberValue(v); else writer.WriteNullValue();
    }
}

public sealed record EeeScoreDetails(
    [property: JsonPropertyName("score")] double Score,
    [property: JsonPropertyName("details"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? Details = null);

public sealed record EeeResult(
    [property: JsonPropertyName("evaluation_name")] string EvaluationName,
    [property: JsonPropertyName("source_data")] EeeSourceData SourceData,
    [property: JsonPropertyName("metric_config")] EeeMetricConfig MetricConfig,
    [property: JsonPropertyName("score_details")] EeeScoreDetails ScoreDetails,
    [property: JsonPropertyName("evaluation_result_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EvaluationResultId = null,
    [property: JsonPropertyName("evaluation_timestamp"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EvaluationTimestamp = null,
    [property: JsonPropertyName("sourceUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceUrl = null);

public sealed record EeeRecord(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("evaluation_id")] string EvaluationId,
    [property: JsonPropertyName("retrieved_timestamp")] string RetrievedTimestamp,
    [property: JsonPropertyName("source_metadata")] EeeSourceMetadata SourceMetadata,
    [property: JsonPropertyName("model_info")] EeeModelInfo ModelInfo,
    [property: JsonPropertyName("eval_library")] EeeLibrary EvalLibrary,
    [property: JsonPropertyName("evaluation_results")] IReadOnlyList<EeeResult> EvaluationResults,
    [property: JsonPropertyName("evaluation_timestamp"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EvaluationTimestamp = null)
{
    public const string SchemaVersionWritten = "0.3.0";
}
