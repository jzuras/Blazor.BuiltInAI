using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi.Responses;

/// <summary>OpenAI Responses API request body (POST /v1/responses).</summary>
internal sealed record ResponseRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("input")] JsonElement Input,
    [property: JsonPropertyName("instructions")] string? Instructions = null,
    [property: JsonPropertyName("stream")] bool Stream = false,
    [property: JsonPropertyName("tools")] IReadOnlyList<ResponseTool>? Tools = null,
    [property: JsonPropertyName("previous_response_id")] string? PreviousResponseId = null);
