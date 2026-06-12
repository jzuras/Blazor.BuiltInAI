namespace Blazor.BuiltInAI.Models;

/// <summary>Declares an expected input modality for a session.</summary>
public sealed class AiExpectedInput
{
    /// <summary>
    /// The input type. Supported values: <c>"text"</c>, <c>"image"</c>, <c>"audio"</c>.
    /// </summary>
    public required string Type { get; init; }

    /// <summary>
    /// BCP 47 language codes for the expected input (e.g. <c>"en"</c>, <c>"es"</c>, <c>"ja"</c>).
    /// </summary>
    public IList<string>? Languages { get; init; }
}
