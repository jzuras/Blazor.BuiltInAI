namespace Blazor.BuiltInAI.Bridge.Models.OpenAi.Responses;

/// <summary>
/// Bundles a named SSE event type with its payload for the Responses API streaming protocol.
/// Serialized as two lines: <c>event: {Event}\ndata: {Data as JSON}\n\n</c>.
/// </summary>
internal sealed record StreamEvent(string Event, object Data);
