using System.Text.Json.Serialization;

namespace Blazor.BuiltInAI.Bridge.Models.OpenAi.Responses;

/// <summary>
/// An item in the <see cref="ResponseBody.Output"/> array, discriminated by <see cref="Type"/>.
/// <para>
/// <c>"message"</c> items populate <see cref="Role"/> and <see cref="Content"/>.
/// <c>"function_call"</c> items populate <see cref="CallId"/>, <see cref="Name"/>, and <see cref="Arguments"/>.
/// Both shapes share <see cref="Type"/> and <see cref="Id"/>; type-specific fields are suppressed when null
/// so clients receive a clean wire shape for each discriminant.
/// </para>
/// </summary>
internal sealed record ResponseOutputItem(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("status"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Status = null,
    [property: JsonPropertyName("role"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null,
    [property: JsonPropertyName("content"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ResponseContentPart>? Content = null,
    [property: JsonPropertyName("call_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CallId = null,
    [property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonPropertyName("arguments"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Arguments = null);
