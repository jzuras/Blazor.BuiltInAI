namespace Blazor.BuiltInAI.Models;

/// <summary>Declares an expected output modality for a session.</summary>
public sealed class AiExpectedOutput
{
    /// <summary>
    /// The output type. Currently only <c>"text"</c> is supported.
    /// </summary>
    public required string Type { get; init; }

    /// <summary>
    /// BCP 47 language codes for the expected output (e.g. <c>"en"</c>, <c>"es"</c>, <c>"ja"</c>).
    /// </summary>
    /// <remarks>
    /// Omitting this causes Chrome to log: <em>"No output language was specified in a LanguageModel
    /// API request."</em> Always specify at least one language code.
    /// </remarks>
    public IList<string>? Languages { get; init; }
}
