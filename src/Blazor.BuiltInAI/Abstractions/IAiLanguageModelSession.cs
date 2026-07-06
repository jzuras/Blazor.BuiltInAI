using Blazor.BuiltInAI.Abstractions.Tools;
using Blazor.BuiltInAI.Models;

namespace Blazor.BuiltInAI.Abstractions;

/// <summary>
/// A single conversation session with the on-device language model.
/// Wraps the JS <c>LanguageModel</c> session object.
/// Always dispose via <c>await using</c> to release VRAM.
/// </summary>
public interface IAiLanguageModelSession : IAsyncDisposable
{
    /// <summary>
    /// Sends a prompt and waits for the complete response.
    /// </summary>
    /// <param name="text">The prompt text.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The model's full response text.</returns>
    Task<string> PromptAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a prompt and streams the response as delta chunks.
    /// </summary>
    /// <param name="text">The prompt text.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// An async sequence of delta strings. Each chunk is NEW text only — accumulate with <c>+=</c>.
    /// </returns>
    /// <remarks>
    /// When the session was created with tools via <see cref="Blazor.BuiltInAI.Models.AiSessionOptions.Tools"/>, the first
    /// streaming phase performs tool routing internally and no chunks are yielded until a tool has
    /// been dispatched and the follow-up response begins. Response latency is therefore higher and
    /// the first chunk arrives later than in toolless sessions.
    /// To supply tools per-call rather than at session creation, use the overload that accepts
    /// an <c>IReadOnlyList&lt;AiLanguageModelTool&gt;</c> parameter.
    /// </remarks>
    IAsyncEnumerable<string> PromptStreamingAsync(
        string text,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a prompt and streams the response as delta chunks, using the supplied tools for this
    /// call only. History accumulates on this session regardless of which tools were used.
    /// </summary>
    /// <param name="text">The prompt text.</param>
    /// <param name="tools">
    /// Tools available for this call. Overrides any tools declared on <see cref="Blazor.BuiltInAI.Models.AiSessionOptions.Tools"/>
    /// for this invocation. Must contain at least one tool.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// An async sequence of delta strings. Each chunk is NEW text only — accumulate with <c>+=</c>.
    /// </returns>
    /// <remarks>
    /// Use this overload when tool definitions arrive per-request rather than being fixed at session
    /// creation time. The routing kludge runs on a clone of this session; the clean user→assistant
    /// exchange is appended to this session's history after the call completes.
    /// See <c>per-call-tools-design.md</c> for full rationale.
    /// </remarks>
    IAsyncEnumerable<string> PromptStreamingAsync(
        string text,
        IReadOnlyList<AiLanguageModelTool> tools,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Aborts any active streaming operation on this session.
    /// </summary>
    /// <remarks>
    /// Prefer cancelling via the <see cref="CancellationToken"/> passed to
    /// <c>PromptStreamingAsync</c>. Use this method when a token is unavailable —
    /// for example, from a Blazor button click handler.
    /// Safe to call when no streaming is in progress — it is a no-op in that case.
    /// </remarks>
    Task AbortStreamingAsync();

    /// <summary>
    /// Sends a prompt constrained to the schema of the provided tools, dispatches the result
    /// to the matching tool, and returns the final answer.
    /// </summary>
    /// <typeparam name="TResult">The expected return type of the final answer.</typeparam>
    /// <param name="text">The prompt text.</param>
    /// <param name="tools">The tools available for dispatch.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <remarks>
    /// This is a workaround using <c>responseConstraint</c>, not native tool use.
    /// Native tool use is not yet shipped in any Chrome version as of Chrome 148.
    /// <para>
    /// User text is placed under an explicit delimiter to reduce prompt injection risk.
    /// Callers should still sanitize or validate input before passing it here.
    /// </para>
    /// </remarks>
    Task<TResult> PromptWithToolsAsync<TResult>(
        string text,
        IReadOnlyList<IAiToolDescriptor> tools,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Appends completed conversation turns to the session history without generating a response.
    /// Use this to inject exchanges that happened on a cloned or temporary session so that
    /// the persistent session's history stays coherent across requests.
    /// </summary>
    /// <param name="turns">The turns to append. Only "user" and "assistant" roles are accepted.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task AppendTurnsAsync(IList<AiInitialPrompt> turns, CancellationToken cancellationToken = default);

    /// <summary>Number of tokens consumed so far in this session.</summary>
    int ContextUsage { get; }

    /// <summary>Total token capacity of this session's context window.</summary>
    int ContextWindow { get; }
}
