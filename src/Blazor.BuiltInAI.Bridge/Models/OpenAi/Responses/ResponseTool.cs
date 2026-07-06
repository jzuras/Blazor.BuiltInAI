using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi.Responses;

/// <summary>
/// Tool definition in the OpenAI Responses API format. Unlike Chat Completions,
/// the Responses API places name/description/parameters at the top level of the tool
/// object rather than nested under a "function" envelope.
/// </summary>
internal sealed record ResponseTool(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("parameters")] JsonElement Parameters = default);
