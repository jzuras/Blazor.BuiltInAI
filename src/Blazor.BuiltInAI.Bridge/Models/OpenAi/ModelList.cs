using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi;

/// <summary>Metadata for a single model entry in the <c>GET /v1/models</c> response.</summary>
internal sealed record ModelInfo(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("created")] long Created,
    [property: JsonPropertyName("owned_by")] string OwnedBy);

/// <summary>The <c>GET /v1/models</c> response envelope.</summary>
internal sealed record ModelListResponse(
    [property: JsonPropertyName("object")] string Object,
    [property: JsonPropertyName("data")] IReadOnlyList<ModelInfo> Data);
