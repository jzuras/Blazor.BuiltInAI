using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Blazor.BuiltInAI.Bridge.Models;
using Blazor.BuiltInAI.Bridge.Models.OpenAi;

namespace Blazor.BuiltInAI.Bridge.Services;

/// <summary>
/// Singleton in-process bus that routes OpenAI API requests to the Blazor Server circuit
/// where <c>window.LanguageModel</c> JS interop is available.
/// </summary>
/// <remarks>
/// The Bridge Blazor component reads from <see cref="Reader"/> and executes requests against
/// the local AI session. Minimal API endpoints call <see cref="RequestCompletionAsync"/> or
/// <see cref="RequestStreamingAsync"/> to enqueue a request and await its result.
/// The bridge requires a browser tab with the <c>/bridge</c> page open; without it,
/// <see cref="State"/> remains <see cref="BridgeState.Disconnected"/> and requests are rejected.
/// </remarks>
internal sealed class LocalAiBridgeService
{
    private static TimeSpan RequestTimeout { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the Execute delegate waits for a tool result before giving up.
    /// Shorter than <see cref="PendingToolSession.ExpiresAt"/> so the delegate
    /// always cleans up before the lazy expiry check fires.
    /// </summary>
    internal static TimeSpan ToolResultTimeout { get; } = TimeSpan.FromMinutes(2);

    private Channel<PendingCompletion> PendingChannel { get; } =
        Channel.CreateUnbounded<PendingCompletion>(
            new UnboundedChannelOptions { SingleReader = true });

    // Keyed by call_id. The Execute delegate registers here; the second request completes the TCS.
    private ConcurrentDictionary<string, PendingToolSession> PendingToolSessions { get; } = new();

    /// <summary>Gets the current connection state of the browser bridge.</summary>
    internal BridgeState State { get; set; } = BridgeState.Disconnected;

    /// <summary>Gets the channel reader consumed by the Bridge component.</summary>
    internal ChannelReader<PendingCompletion> Reader => this.PendingChannel.Reader;

    /// <summary>
    /// Enqueues a non-streaming completion request and returns the full generated text
    /// once the bridge has finished executing it.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the bridge is not connected.</exception>
    /// <exception cref="TimeoutException">Thrown when the bridge does not respond within 60 seconds.</exception>
    internal async Task<string> RequestCompletionAsync(
        ChatCompletionRequest request,
        CancellationToken cancellationToken)
    {
        this.ThrowIfDisconnected();
        var pending = new NonStreamingCompletion(request);
        this.PendingChannel.Writer.TryWrite(pending);
        return await pending.Tcs.Task.WaitAsync(RequestTimeout, cancellationToken);
    }

    /// <summary>
    /// Enqueues a session reset request and waits for the bridge to destroy and recreate
    /// the AI session. Useful for releasing VRAM between test runs.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the bridge is not connected.</exception>
    /// <exception cref="TimeoutException">Thrown when the bridge does not respond within 30 seconds.</exception>
    internal async Task RequestSessionResetAsync(CancellationToken cancellationToken)
    {
        this.ThrowIfDisconnected();
        var pending = new ResetSessionCompletion();
        this.PendingChannel.Writer.TryWrite(pending);
        await pending.Tcs.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
    }

    /// <summary>
    /// Enqueues a streaming completion request and yields <see cref="BridgeMessage"/> instances
    /// as the bridge receives them — either <see cref="TextChunk"/> for model text or
    /// <see cref="ToolCallRequest"/> when the model selects a tool.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the bridge is not connected.</exception>
    internal async IAsyncEnumerable<BridgeMessage> RequestStreamingAsync(
        ChatCompletionRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        this.ThrowIfDisconnected();
        var pending = new StreamingCompletion(request);
        this.PendingChannel.Writer.TryWrite(pending);

        // When the HTTP client disconnects, cancel the bridge-side generation for this request.
        // The registration is disposed when the iterator exits (normally or via cancellation).
        using var cancelReg = cancellationToken.Register(pending.CancelRequest);

        await foreach (var message in pending.Reader.ReadAllAsync(cancellationToken))
        {
            yield return message;
        }
    }

    /// <summary>
    /// Registers a pending tool session keyed by <paramref name="callId"/>.
    /// Returns the <see cref="TaskCompletionSource{T}"/> that the Execute delegate should await.
    /// </summary>
    /// <param name="callId">The unique call ID assigned by the Execute delegate.</param>
    /// <param name="reader">
    /// The first request's outbound channel reader — stored so the second request can stream
    /// the model's final answer directly from it.
    /// </param>
    internal TaskCompletionSource<string> RegisterToolSession(
        string callId,
        ChannelReader<BridgeMessage> reader)
    {
        var session = new PendingToolSession(reader);
        this.PendingToolSessions[callId] = session;
        return session.Tcs;
    }

    /// <summary>
    /// Completes the pending tool session for <paramref name="callId"/> with
    /// <paramref name="toolResult"/> and returns its outbound channel reader for streaming
    /// the model's final answer to the second request.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> and sets <paramref name="reader"/> if the session was found and
    /// not expired. <see langword="false"/> if the call ID is unknown or the session has expired.
    /// </returns>
    internal bool TryGetContinuation(
        string callId,
        string toolResult,
        out ChannelReader<BridgeMessage>? reader)
    {
        if (!this.PendingToolSessions.TryRemove(callId, out var session))
        {
            reader = null;
            return false;
        }

        if (session.ExpiresAt < DateTimeOffset.UtcNow)
        {
            // Fault the TCS so the Execute delegate unblocks rather than hanging until WaitAsync times out.
            session.Tcs.TrySetException(new TimeoutException("Tool session expired before the client returned a result."));
            reader = null;
            return false;
        }

        session.Tcs.TrySetResult(toolResult);
        reader = session.Reader;
        return true;
    }

    /// <summary>
    /// Removes a tool session without completing it. Called by the Execute delegate
    /// when its <see cref="ToolResultTimeout"/> fires before the client returns a result.
    /// </summary>
    internal void RemoveToolSession(string callId) =>
        this.PendingToolSessions.TryRemove(callId, out _);

    private void ThrowIfDisconnected()
    {
        if (this.State == BridgeState.Disconnected)
        {
            throw new InvalidOperationException(
                "The AI bridge is not connected. Open http://localhost:<port>/bridge in Chrome.");
        }
    }
}
