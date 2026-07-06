using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi.Responses;

/// <summary>A content part within a message output item. Currently only <c>output_text</c> is produced by this bridge.</summary>
internal sealed record ResponseContentPart(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("annotations")] IReadOnlyList<object> Annotations = null!)
{
    // Default to empty list so the wire shape matches the real API (annotations: []).
    // WhenWritingNull suppression is not set on this property — an empty array is not null
    // and will always serialize as [].
    public static ResponseContentPart OutputText(string text) =>
        new("output_text", text, []);
}
