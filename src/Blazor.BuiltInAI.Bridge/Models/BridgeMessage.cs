namespace Blazor.BuiltInAI.Bridge.Models;

/// <summary>
/// A message sent from the bridge component to the streaming endpoint handler over
/// <see cref="PendingCompletion"/>.<see cref="StreamingCompletion.OutboundChannel"/>.
/// </summary>
internal abstract class BridgeMessage { }

/// <summary>A text chunk from the model's streaming response.</summary>
internal sealed class TextChunk : BridgeMessage
{
    internal string Content { get; }
    internal TextChunk(string content) => this.Content = content;
}

/// <summary>
/// A tool call selected by the model. The endpoint handler sends an SSE tool_call event
/// to the client and waits for the client to POST the result to
/// <c>POST /v1/tool-results/{CallId}</c> before the model can continue.
/// </summary>
internal sealed class ToolCallRequest : BridgeMessage
{
    internal string CallId { get; }
    internal string ToolName { get; }
    internal string ArgsJson { get; }

    internal ToolCallRequest(string callId, string toolName, string argsJson)
    {
        this.CallId = callId;
        this.ToolName = toolName;
        this.ArgsJson = argsJson;
    }
}
