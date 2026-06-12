using System.Threading.Channels;
using Microsoft.JSInterop;

namespace Blazor.BuiltInAI.Internal;

/// <summary>
/// Receives streaming chunks from the JS <c>beginStreaming</c> callback and exposes them
/// as a <see cref="ChannelReader{T}"/> for consumption by
/// <see cref="Services.AiLanguageModelSession.PromptStreamingAsync"/>.
/// </summary>
/// <remarks>
/// Passed to JS as a <c>DotNetObjectReference</c>. JS calls <see cref="OnChunk"/>,
/// <see cref="OnComplete"/>, or <see cref="OnError"/> as the stream progresses.
/// </remarks>
internal sealed class StreamingCallbackBridge : IDisposable
{
    private Channel<string> MessageChannel { get; }
    internal ChannelWriter<string> Writer { get; }
    private bool Disposed { get; set; }

    internal StreamingCallbackBridge()
    {
        this.MessageChannel = Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true });
        this.Writer = this.MessageChannel.Writer;
    }

    /// <summary>Gets the reader used to consume streamed chunks.</summary>
    internal ChannelReader<string> Reader => this.MessageChannel.Reader;

    #region JSInvokable callbacks

    /// <summary>Called by JS for each streamed token delta.</summary>
    [JSInvokable]
    public void OnChunk(string delta) => this.Writer.TryWrite(delta);

    /// <summary>Called by JS when the stream completes normally.</summary>
    [JSInvokable]
    public void OnComplete() => this.Writer.TryComplete();

    /// <summary>Called by JS when the stream ends with an error.</summary>
    [JSInvokable]
    public void OnError(string errorJson) =>
        this.Writer.TryComplete(JsErrorMapper.MapFromJson(errorJson));

    #endregion

    #region Disposal

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.Disposed)
        {
            return;
        }

        this.Disposed = true;
        this.Writer.TryComplete();
    }

    #endregion
}
