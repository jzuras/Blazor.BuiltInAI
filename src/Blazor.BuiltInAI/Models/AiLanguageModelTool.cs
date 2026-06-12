using System.Text.Json;

namespace Blazor.BuiltInAI.Models;

/// <summary>
/// Defines a tool that the language model can invoke during a conversation.
/// </summary>
/// <remarks>
/// This type matches the shape of the W3C Prompt API <c>LanguageModelTool</c> dictionary,
/// which is specified but not yet shipped in Chrome as of June 2026. When native tool
/// calling lands, the wrapper will pass these definitions directly to
/// <c>LanguageModel.create()</c>; until then, the wrapper uses a JSON routing kludge
/// internally — see <c>tool-calling-plan.md</c>.
/// </remarks>
public sealed class AiLanguageModelTool
{
    /// <summary>The unique name used to identify this tool in dispatch payloads.</summary>
    public required string Name { get; init; }

    /// <summary>A human-readable description of what the tool does.</summary>
    public required string Description { get; init; }

    /// <summary>
    /// JSON Schema object describing the tool's input parameters.
    /// Use <see cref="JsonElement.Clone"/> to store a standalone copy when
    /// the source <see cref="JsonDocument"/> will be disposed.
    /// </summary>
    public required JsonElement InputSchema { get; init; }

    /// <summary>
    /// Invoked by the wrapper when the model selects this tool.
    /// Receives a <see cref="JsonElement"/> containing only the tool's parameter fields —
    /// the <c>"tool"</c> key is stripped before invocation.
    /// Returns the result string to feed back to the model.
    /// </summary>
    /// <example>
    /// For a tool with parameters <c>city</c> and <c>unit</c>, the element contains:
    /// <c>{"city":"London","unit":"celsius"}</c>.
    /// Access via <c>args.GetProperty("city").GetString()</c>.
    /// </example>
    public required Func<JsonElement, Task<string>> Execute { get; init; }
}
