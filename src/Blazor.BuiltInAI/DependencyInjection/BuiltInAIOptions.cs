namespace Blazor.BuiltInAI.DependencyInjection;

/// <summary>
/// Internal placeholder for future library configuration options.
/// </summary>
internal sealed class BuiltInAIOptions
{
    /// <summary>
    /// Maximum number of tool-dispatch rounds before aborting.
    /// Used in Phase 4 (<c>PromptWithToolsAsync</c>). Default: <c>3</c>.
    /// </summary>
    public int MaxToolRounds { get; set; } = 3;
}
