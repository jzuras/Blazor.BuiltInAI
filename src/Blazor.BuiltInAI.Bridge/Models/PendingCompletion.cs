using System.Threading.Channels;
using Blazor.BuiltInAI.Bridge.Models.OpenAi;

namespace Blazor.BuiltInAI.Bridge.Models;

/// <summary>
/// Base class for a completion request queued by an API endpoint and waiting
/// to be executed by the Bridge Blazor component.
/// </summary>
internal abstract class PendingCompletion
{
    /// <summary>Gets the OpenAI-format request payload.</summary>
    internal ChatCompletionRequest Request { get; }

    /// <summary>Stores the request payload.</summary>
    protected PendingCompletion(ChatCompletionRequest request) => this.Request = request;
}

/// <summary>
/// A non-streaming completion whose generated text is delivered via a
/// <see cref="TaskCompletionSource{T}"/> once the bridge has the full response.
/// </summary>
internal sealed class NonStreamingCompletion : PendingCompletion
{
    /// <summary>
    /// Gets the TCS that the bridge component completes with the generated text,
    /// or faults if the session throws.
    /// </summary>
    internal TaskCompletionSource<string> Tcs { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Stores the request payload.</summary>
    internal NonStreamingCompletion(ChatCompletionRequest request) : base(request) { }
}

/// <summary>
/// A control request to destroy and recreate the AI session, freeing VRAM.
/// Routed through the existing pump channel so it is sequenced with active requests.
/// </summary>
internal sealed class ResetSessionCompletion : PendingCompletion
{
    internal TaskCompletionSource<string> Tcs { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal ResetSessionCompletion()
        : base(new ChatCompletionRequest(Model: string.Empty, Messages: [])) { }
}

/// <summary>
/// A streaming completion whose messages are delivered via a <see cref="Channel{T}"/>
/// as the bridge receives them. Messages are either text chunks or tool call requests.
/// </summary>
internal sealed class StreamingCompletion : PendingCompletion
{
    private Channel<BridgeMessage> OutboundChannel { get; } =
        Channel.CreateUnbounded<BridgeMessage>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Gets the writer — owned by the bridge component.</summary>
    internal ChannelWriter<BridgeMessage> Writer => this.OutboundChannel.Writer;

    /// <summary>Gets the reader — owned by the streaming endpoint handler.</summary>
    internal ChannelReader<BridgeMessage> Reader => this.OutboundChannel.Reader;

    /// <summary>
    /// Fires when the HTTP client disconnects mid-stream. Separate from the bridge-level
    /// shutdown token — cancelling this stops only this request, not the whole bridge.
    /// </summary>
    private CancellationTokenSource RequestCts { get; } = new();

    /// <summary>Token that fires when the HTTP client disconnects.</summary>
    internal CancellationToken RequestCancelled => this.RequestCts.Token;

    /// <summary>Called by <see cref="Services.LocalAiBridgeService"/> when the HTTP client disconnects.</summary>
    internal void CancelRequest() => this.RequestCts.Cancel();

    /// <summary>Stores the request payload.</summary>
    internal StreamingCompletion(ChatCompletionRequest request) : base(request) { }
}
