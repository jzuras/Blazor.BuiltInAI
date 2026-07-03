using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi;

/// <summary>An OpenAI-format tool definition sent by the client in a completion request.</summary>
internal sealed record OpenAiTool(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("function")] OpenAiFunction Function);

/// <summary>The function definition within an <see cref="OpenAiTool"/>.</summary>
internal sealed record OpenAiFunction(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("parameters")] JsonElement Parameters);

/// <summary>A tool call selected by the model, returned to the client in a streaming delta.</summary>
internal sealed record OpenAiToolCall(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("function")] OpenAiToolCallFunction Function);

/// <summary>The function name and JSON-encoded arguments within a tool call.</summary>
internal sealed record OpenAiToolCallFunction(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("arguments")] string Arguments);
