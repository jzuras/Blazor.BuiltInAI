using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi.Responses;

/// <summary>OpenAI Responses API non-streaming response envelope.</summary>
internal sealed record ResponseBody(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created_at")] long CreatedAt,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("output")] IReadOnlyList<ResponseOutputItem> Output,
    [property: JsonPropertyName("usage")] ResponseUsage Usage);
