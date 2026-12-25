using System.Text.Json.Serialization;

namespace TwoSolution.LocalAiPilot.Abstractions.Protocol;

// benchmark: GET {base}/results -> a JSON array of evaluation records in the Every Eval Ever schema
// (https://github.com/evaleval/every_eval_ever, eval.schema.json 0.2.x/0.3.x, MIT). Only the fields LocalAiPilot reads
// or writes are modelled; a per-result link to the model's entry goes to score_details.details.source_url (or a
// result-level "sourceUrl").

public sealed record EeeSourceMetadata(
    [property: JsonPropertyName("source_name")] string? SourceName,
    [property: JsonPropertyName("source_type")] string SourceType,
    [property: JsonPropertyName("source_organization_name")] string SourceOrganizationName,
    [property: JsonPropertyName("evaluator_relationship")] string EvaluatorRelationship,
    [property: JsonPropertyName("source_organization_url")] string? SourceOrganizationUrl = null,
    [property: JsonPropertyName("additional_details")] IReadOnlyDictionary<string, string>? AdditionalDetails = null);

public sealed record EeeModelInfo(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("additional_details")] IReadOnlyDictionary<string, string> AdditionalDetails,
    [property: JsonPropertyName("developer")] string? Developer = null);

public sealed record EeeLibrary(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version);

public sealed record EeeSourceData(
    [property: JsonPropertyName("dataset_name")] string DatasetName,
    [property: JsonPropertyName("source_type")] string SourceType,
    [property: JsonPropertyName("url")] IReadOnlyList<string>? Url = null,
    [property: JsonPropertyName("hf_repo")] string? HfRepo = null);

public sealed record EeeMetricConfig(
    [property: JsonPropertyName("lower_is_better")] bool LowerIsBetter,
    [property: JsonPropertyName("evaluation_description")] string? EvaluationDescription = null,
    [property: JsonPropertyName("metric_id")] string? MetricId = null,
    [property: JsonPropertyName("metric_name")] string? MetricName = null,
    [property: JsonPropertyName("metric_unit")] string? MetricUnit = null,
    [property: JsonPropertyName("score_type")] string? ScoreType = null,
    [property: JsonPropertyName("min_score")] double? MinScore = null,
    [property: JsonPropertyName("max_score")] double? MaxScore = null);

public sealed record EeeScoreDetails(
    [property: JsonPropertyName("score")] double Score,
    [property: JsonPropertyName("details")] IReadOnlyDictionary<string, string>? Details = null);

public sealed record EeeResult(
    [property: JsonPropertyName("evaluation_name")] string EvaluationName,
    [property: JsonPropertyName("source_data")] EeeSourceData SourceData,
    [property: JsonPropertyName("metric_config")] EeeMetricConfig MetricConfig,
    [property: JsonPropertyName("score_details")] EeeScoreDetails ScoreDetails,
    [property: JsonPropertyName("evaluation_result_id")] string? EvaluationResultId = null,
    [property: JsonPropertyName("evaluation_timestamp")] string? EvaluationTimestamp = null,
    [property: JsonPropertyName("sourceUrl")] string? SourceUrl = null);

public sealed record EeeRecord(
    [property: JsonPropertyName("schema_version")] string SchemaVersion,
    [property: JsonPropertyName("evaluation_id")] string EvaluationId,
    [property: JsonPropertyName("retrieved_timestamp")] string RetrievedTimestamp,
    [property: JsonPropertyName("source_metadata")] EeeSourceMetadata SourceMetadata,
    [property: JsonPropertyName("model_info")] EeeModelInfo ModelInfo,
    [property: JsonPropertyName("eval_library")] EeeLibrary EvalLibrary,
    [property: JsonPropertyName("evaluation_results")] IReadOnlyList<EeeResult> EvaluationResults,
    [property: JsonPropertyName("evaluation_timestamp")] string? EvaluationTimestamp = null)
{
    public const string SchemaVersionWritten = "0.3.0";
}
