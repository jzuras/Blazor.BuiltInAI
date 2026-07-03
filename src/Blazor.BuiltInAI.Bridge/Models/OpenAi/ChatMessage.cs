using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi;

/// <summary>A single message in an OpenAI chat conversation.</summary>
internal sealed record ChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("tool_call_id")] string? ToolCallId = null);
