using System.Threading.Channels;

namespace Blazor.BuiltInAI.Bridge.Models;

/// <summary>
/// Stores state for an in-progress tool call round-trip between the first and second
/// <c>POST /v1/chat/completions</c> requests.
/// </summary>
/// <remarks>
/// The first request's endpoint handler breaks out of the SSE stream after emitting the
/// tool_call chunk. This session keeps the bridge component's outbound channel alive so
/// the second request (which delivers the tool result) can stream the model's final answer
/// directly from that channel without re-routing through the pump.
/// </remarks>
internal sealed class PendingToolSession
{
    /// <summary>
    /// Completed by <see cref="Services.LocalAiBridgeService.TryGetContinuation"/> with
    /// the tool result from the second request. The Execute delegate in the bridge component
    /// awaits this TCS and returns the result to the library so it can generate the final answer.
    /// </summary>
    internal TaskCompletionSource<string> Tcs { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// The first request's outbound channel reader. The second request's
    /// <c>StreamContinuationAsync</c> reads the model's final answer directly from this reader.
    /// </summary>
    internal ChannelReader<BridgeMessage> Reader { get; }

    /// <summary>
    /// Sessions expire after 5 minutes. Checked lazily in
    /// <see cref="Services.LocalAiBridgeService.TryGetContinuation"/>.
    /// </summary>
    internal DateTimeOffset ExpiresAt { get; } = DateTimeOffset.UtcNow.AddMinutes(5);

    internal PendingToolSession(ChannelReader<BridgeMessage> reader) => this.Reader = reader;
}
