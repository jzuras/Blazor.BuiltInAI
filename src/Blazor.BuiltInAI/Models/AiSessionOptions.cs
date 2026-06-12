using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Models;

/// <summary>
/// Configuration options for creating a language model session.
/// </summary>
public sealed class AiSessionOptions
{
    /// <summary>
    /// Initial conversation history, including any system prompt.
    /// Use <see cref="AiInitialPrompt.System"/> to set a system instruction.
    /// </summary>
    /// <remarks>
    /// The Chrome Prompt API does not have a <c>systemPrompt</c> field — it is not in the W3C spec
    /// and is silently ignored if passed to <c>lm.create()</c>. Always use
    /// <c>InitialPrompts = [AiInitialPrompt.System("...")]</c> instead.
    /// </remarks>
    public IList<AiInitialPrompt> InitialPrompts { get; init; } = [];

    /// <summary>
    /// Expected input modalities. <see langword="null"/> means the default (<c>"text"</c>).
    /// </summary>
    public IList<AiExpectedInput>? ExpectedInputs { get; init; }

    /// <summary>
    /// Expected output modalities. <see langword="null"/> means the default (<c>"text"</c>).
    /// </summary>
    /// <remarks>
    /// Always include a <c>Languages</c> list on each entry to suppress Chrome's console warning:
    /// <em>"No output language was specified in a LanguageModel API request."</em>
    /// Example: <c>ExpectedOutputs = [new AiExpectedOutput { Type = "text", Languages = ["en"] }]</c>.
    /// </remarks>
    public IList<AiExpectedOutput>? ExpectedOutputs { get; init; }

    /// <summary>
    /// Tools available to the model during this session.
    /// </summary>
    /// <remarks>
    /// Not serialised to JS — the wrapper handles tool routing internally via a kludge
    /// until Chrome ships native tool calling. At that point this list will be passed
    /// directly to <c>LanguageModel.create()</c>. See <c>tool-calling-plan.md</c>.
    /// </remarks>
    [JsonIgnore]
    public IList<AiLanguageModelTool> Tools { get; init; } = [];
}
