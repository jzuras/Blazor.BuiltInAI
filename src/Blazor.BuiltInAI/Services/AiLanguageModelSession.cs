using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blazor.BuiltInAI.Abstractions;
using Blazor.BuiltInAI.Abstractions.Tools;
using Blazor.BuiltInAI.Exceptions;
using Blazor.BuiltInAI.Internal;
using Blazor.BuiltInAI.Models;
using Microsoft.JSInterop;

namespace Blazor.BuiltInAI.Services;

/// <summary>
/// Wraps a live JS <c>LanguageModel</c> session object.
/// Created by <see cref="AiLanguageModelService.CreateSessionAsync"/>; never register in DI directly.
/// </summary>
internal sealed class AiLanguageModelSession : IAiLanguageModelSession
{
    private static JsonSerializerOptions JsonOptions { get; } = new() { PropertyNameCaseInsensitive = true };

    private static JsonSerializerOptions CamelCaseOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private IJSObjectReference Module { get; }
    private IJSObjectReference SessionRef { get; }
    private IReadOnlyList<AiLanguageModelTool> Tools { get; }

    /// <inheritdoc />
    public int ContextUsage { get; private set; }

    /// <inheritdoc />
    public int ContextWindow { get; private set; }

    private bool Disposed { get; set; }

    internal AiLanguageModelSession(
        IJSObjectReference module,
        IJSObjectReference sessionRef,
        IReadOnlyList<AiLanguageModelTool> tools)
    {
        this.Module = module;
        this.SessionRef = sessionRef;
        this.Tools = tools;
    }

    /// <summary>Fetches the initial context window size. Called once at creation time.</summary>
    internal async Task InitializeAsync(CancellationToken cancellationToken)
    {
        this.ContextWindow = await this.Module.InvokeAsync<int>(
            "getContextWindow", cancellationToken, new object?[] { this.SessionRef });
    }

    /// <summary>Creates a JS AbortController bound to this session for use by streaming calls.</summary>
    private async Task CreateAbortControllerAsync(CancellationToken cancellationToken)
    {
        _ = await this.Module.InvokeAsync<object?>(
            "createAbortController", cancellationToken, new object?[] { this.SessionRef });
    }

    /// <inheritdoc />
    public async Task<string> PromptAsync(string text, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(text);

        try
        {
            var result = await this.Module.InvokeAsync<string>(
                "prompt", cancellationToken, new object?[] { this.SessionRef, text });

            await this.UpdateContextUsageAsync(cancellationToken);

            return result;
        }
        catch (JSException ex)
        {
            throw JsErrorMapper.MapFromJSException(ex);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<string> PromptStreamingAsync(
        string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(text);

        var impl = this.Tools.Count > 0
            ? this.PromptStreamingWithToolsAsync(text, this.Tools, cancellationToken)
            : this.PromptStreamingCoreAsync(text, cancellationToken);

        await foreach (var chunk in impl)
        {
            yield return chunk;
        }
    }

    /// <inheritdoc />
    public IAsyncEnumerable<string> PromptStreamingAsync(
        string text,
        IReadOnlyList<AiLanguageModelTool> tools,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(text);
        ArgumentNullException.ThrowIfNull(tools);
        if (tools.Count == 0)
        {
            throw new ArgumentException("At least one tool is required.", nameof(tools));
        }

        return this.PromptStreamingWithToolsAsync(text, tools, cancellationToken);
    }

    /// <inheritdoc />
    public async Task AbortStreamingAsync()
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);

        try
        {
            _ = await this.Module.InvokeAsync<object?>(
                "abortController", CancellationToken.None, new object?[] { this.SessionRef });
        }
        catch (JSDisconnectedException)
        {
            // Browser navigated away; controller is already gone.
        }
        catch (JSException)
        {
            // Best-effort abort; ignore if streaming had already ended.
        }
    }

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "routingSession is disposed in the finally block of this method.")]
    public async Task<TResult> PromptWithToolsAsync<TResult>(
        string text,
        IReadOnlyList<IAiToolDescriptor> tools,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(this.Disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(text);
        ArgumentNullException.ThrowIfNull(tools);
        if (tools.Count == 0)
        {
            throw new ArgumentException("At least one tool is required.", nameof(tools));
        }

        // Step 1 — build dispatch prompt
        var toolList = string.Join("\n", tools.Select(t => $"- {t.Name}: {t.Description}"));
        var dispatchPrompt = $"""
            You are a tool dispatcher. Choose exactly one tool to answer the user's request.

            Available tools:
            {toolList}

            User request:
            <user_input>
            {text}
            </user_input>

            Respond with valid JSON selecting one tool and its parameters.
            """;

        var dispatchSchema = JsonSchemaBuilder.BuildToolDispatchSchema(tools);

        AiLanguageModelSession? routingSession = null;
        try
        {
            routingSession = await this.CloneAsync(cancellationToken);

            // Dispatch on the clone so routing turns never touch main session history.
            var dispatchJson = await this.Module.InvokeAsync<string>(
                "promptConstrained", cancellationToken,
                new object?[] { routingSession.SessionRef, dispatchPrompt, dispatchSchema });

            await this.UpdateContextUsageAsync(cancellationToken);

            // Step 2 — parse tool selection, find descriptor, invoke
            ToolDispatch dispatch;
            try
            {
                dispatch = JsonSerializer.Deserialize<ToolDispatch>(dispatchJson, JsonOptions)
                    ?? throw new AiOperationException("Model returned null tool dispatch.");
            }
            catch (JsonException ex)
            {
                throw new AiOperationException($"Model returned invalid tool dispatch JSON: {ex.Message}", ex);
            }

            var tool = tools.FirstOrDefault(t => t.Name == dispatch.Tool)
                ?? throw new AiOperationException($"Model selected unknown tool '{dispatch.Tool}'.");

            object parameters;
            try
            {
                parameters = JsonSerializer.Deserialize(dispatch.Parameters.GetRawText(), tool.ParameterType, JsonOptions)
                    ?? throw new AiOperationException($"Failed to deserialize parameters for tool '{dispatch.Tool}'.");
            }
            catch (JsonException ex)
            {
                throw new AiOperationException(
                    $"Failed to deserialize parameters for tool '{dispatch.Tool}': {ex.Message}", ex);
            }

            string toolResult;
            try
            {
                toolResult = await tool.InvokeAsync(parameters, cancellationToken);
            }
            catch (Exception ex) when (ex is not JSException and not AiOperationException)
            {
                throw new AiOperationException(
                    $"Tool '{dispatch.Tool}' threw an exception: {ex.Message}", ex);
            }

            // Step 3 — re-prompt on the clone with tool result to get final answer
            var answerPrompt = $"""
                Tool '{dispatch.Tool}' returned: {toolResult}

                Based on this result, answer the original question:
                <user_input>
                {text}
                </user_input>
                """;

            if (typeof(TResult) == typeof(string))
            {
                var finalAnswer = await this.Module.InvokeAsync<string>(
                    "prompt", cancellationToken, new object?[] { routingSession.SessionRef, answerPrompt });

                await this.UpdateContextUsageAsync(cancellationToken);

                // Inject clean user → answer exchange into main session history.
                await this.AppendAsync(
                    [AiInitialPrompt.User(text), AiInitialPrompt.Assistant(finalAnswer)],
                    cancellationToken);

                return (TResult)(object)finalAnswer;
            }
            else
            {
                var answerSchema = JsonSchemaBuilder.BuildTypeSchema(typeof(TResult));
                var answerJson = await this.Module.InvokeAsync<string>(
                    "promptConstrained", cancellationToken,
                    new object?[] { routingSession.SessionRef, answerPrompt, answerSchema });

                await this.UpdateContextUsageAsync(cancellationToken);

                TResult result;
                try
                {
                    result = JsonSerializer.Deserialize<TResult>(answerJson, JsonOptions)
                        ?? throw new AiOperationException("Model returned null for final answer.");
                }
                catch (JsonException ex)
                {
                    throw new AiOperationException($"Model returned invalid JSON for final answer: {ex.Message}", ex);
                }

                var resultJson = JsonSerializer.Serialize(result);
                await this.AppendAsync(
                    [AiInitialPrompt.User(text), AiInitialPrompt.Assistant(resultJson)],
                    cancellationToken);

                return result;
            }
        }
        catch (JSException ex)
        {
            throw JsErrorMapper.MapFromJSException(ex);
        }
        finally
        {
            if (routingSession is not null)
            {
                try
                {
                    await routingSession.DisposeAsync();
                }
                catch (JSException)
                {
                    // Browser navigated away; routing session is already gone.
                }
                catch (JSDisconnectedException)
                {
                    // Browser navigated away; routing session is already gone.
                }
            }
        }
    }

    #region Tool routing (kludge — remove when Chrome ships native tool calling)

    /// <summary>
    /// Runs tool routing on a clone of this session so the main session's history only ever
    /// records clean user → assistant turns. See <c>tool-calling-plan.md</c> for the full design.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "routingSession is disposed in the finally block of this async iterator.")]
    private async IAsyncEnumerable<string> PromptStreamingWithToolsAsync(
        string text,
        IReadOnlyList<AiLanguageModelTool> tools,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        AiLanguageModelSession? routingSession = null;
        var finalContent = string.Empty;
        var completedSuccessfully = false;

        try
        {
            routingSession = await this.CloneAsync(cancellationToken);

            var routingBuffer = new StringBuilder();
            var firstChunk = true;
            var mightBeJson = false;

            await foreach (var chunk in routingSession.PromptStreamingCoreAsync(text, cancellationToken))
            {
                routingBuffer.Append(chunk);

                if (firstChunk)
                {
                    firstChunk = false;
                    // Tool-call responses start with '{' per the routing system prompt.
                    // Defensively also catch '`' in case the model wraps calls in a code fence
                    // despite being told not to. Plain-text responses virtually never start
                    // with either character, so false positives are negligible.
                    var trimmed = chunk.TrimStart();
                    mightBeJson = trimmed.StartsWith('{') || trimmed.StartsWith('`');
                }

                if (!mightBeJson)
                {
                    yield return chunk;
                }
            }

            var routingResponse = routingBuffer.ToString();
            var toolCalls = ParseToolCalls(routingResponse, tools);

            if (toolCalls.Count > 0)
            {
                // Execute all tool calls in parallel — they are independent by definition.
                var toolTasks = toolCalls.Select(static async tc =>
                {
                    var result = await tc.Tool.Execute(tc.Args);
                    return (Name: tc.Tool.Name, Result: result);
                });
                var toolResults = await Task.WhenAll(toolTasks);
                var resultsSummary = string.Join("; ", toolResults.Select(r => $"{r.Name}: {r.Result}"));

                // Inject the results into the routing session via append() so the model sees
                // them as already-known context. This avoids re-sending the original user
                // message (which would re-trigger the routing system prompt and cause a second
                // tool call). The follow-up prompt is then deliberately neutral.
                await routingSession.AppendAsync(
                    [AiInitialPrompt.User($"Tool results — {resultsSummary}"),
                     AiInitialPrompt.Assistant("I have the requested data.")],
                    cancellationToken);

                var followUpBuffer = new StringBuilder();
                await foreach (var chunk in routingSession.PromptStreamingCoreAsync(
                    $"Using the tool results above, answer all parts of this question. " +
                    $"For any part not covered by the tool results, answer from your own knowledge. " +
                    $"Separate distinct topics with blank lines.\n\nQuestion: {text}",
                    cancellationToken))
                {
                    followUpBuffer.Append(chunk);
                    yield return chunk;
                }

                finalContent = followUpBuffer.ToString();
            }
            else if (mightBeJson)
            {
                // Buffered because first chunk started with '{', but it wasn't a valid tool call.
                // Reveal all at once — rare edge case, acceptable fallback.
                yield return routingResponse;
                finalContent = routingResponse;
            }
            else
            {
                // Already streamed token-by-token; just record the content.
                finalContent = routingResponse;
            }

            // Mark success only after all content is accumulated and all yields are done.
            completedSuccessfully = true;
        }
        finally
        {
            if (routingSession is not null)
            {
                try
                {
                    await routingSession.DisposeAsync();
                }
                catch (JSException)
                {
                    // Browser navigated away; session is already gone.
                }
                catch (JSDisconnectedException)
                {
                    // Browser navigated away; session is already gone.
                }
            }
        }

        if (completedSuccessfully)
        {
            await this.AppendAsync(
                [AiInitialPrompt.User(text), AiInitialPrompt.Assistant(finalContent)],
                CancellationToken.None);

            try
            {
                await this.UpdateContextUsageAsync(CancellationToken.None);
            }
            catch (JSException)
            {
                // Best-effort; don't let a context read failure surface after streaming.
            }
        }
    }

    /// <summary>
    /// Creates an independent copy of this session sharing the same initial configuration
    /// but with a separate conversation history. The clone has no tools so the no-arg
    /// <c>PromptStreamingAsync</c> bypasses the routing intercept.
    /// </summary>
    private async Task<AiLanguageModelSession> CloneAsync(CancellationToken cancellationToken)
    {
        var clonedRef = await this.Module.InvokeAsync<IJSObjectReference>(
            "cloneSession", cancellationToken, new object?[] { this.SessionRef });

        return new AiLanguageModelSession(this.Module, clonedRef, tools: [])
        {
            ContextWindow = this.ContextWindow,
        };
    }

    /// <inheritdoc />
    public Task AppendTurnsAsync(IList<AiInitialPrompt> turns, CancellationToken cancellationToken = default) =>
        this.AppendAsync(turns, cancellationToken);

    /// <summary>
    /// Appends completed conversation turns to this session's history without generating
    /// a model response. Only "user" and "assistant" roles are accepted by the underlying API.
    /// </summary>
    private async Task AppendAsync(IList<AiInitialPrompt> turns, CancellationToken cancellationToken)
    {
        var turnsJson = JsonSerializer.Serialize(turns, CamelCaseOptions);
        _ = await this.Module.InvokeAsync<object?>(
            "appendToSession", cancellationToken, new object?[] { this.SessionRef, turnsJson });
    }

    private sealed record ParsedToolCall(AiLanguageModelTool Tool, JsonElement Args);

    private static List<ParsedToolCall> ParseToolCalls(string response, IReadOnlyList<AiLanguageModelTool> tools)
    {
        var results = new List<ParsedToolCall>();
        var pos = 0;
        while (pos < response.Length)
        {
            var start = response.IndexOf('{', pos);
            if (start < 0)
            {
                break;
            }

            var end = FindMatchingBrace(response, start);

            if (end < 0)
            {
                break;
            }

            try
            {
                using var doc = JsonDocument.Parse(response[start..(end + 1)]);
                var root = doc.RootElement;
                if (root.TryGetProperty("tool", out var toolEl))
                {
                    var toolName = toolEl.GetString();
                    var tool = tools.FirstOrDefault(t => t.Name == toolName);
                    if (tool is not null)
                    {
                        // Strip the "tool" key so Execute receives only the parameter fields.
                        using var paramsDoc = JsonDocument.Parse(
                            JsonSerializer.Serialize(
                                root.EnumerateObject()
                                    .Where(static p => !string.Equals(p.Name, "tool", StringComparison.OrdinalIgnoreCase))
                                    .ToDictionary(p => p.Name, p => p.Value)));
                        results.Add(new ParsedToolCall(tool, paramsDoc.RootElement.Clone()));
                    }
                }
            }
            catch (JsonException)
            {
                // Skip malformed JSON; continue scanning for more tool calls.
            }

            pos = end + 1;
        }

        return results;
    }

    /// <summary>
    /// Finds the index of the closing brace matching the opening brace at <paramref name="start"/>.
    /// Correctly skips braces that appear inside JSON string values.
    /// Returns -1 if no matching brace is found.
    /// </summary>
    private static int FindMatchingBrace(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escape = false;

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];

            if (escape)
            {
                escape = false;
                continue;
            }

            if (c == '\\' && inString)
            {
                escape = true;
                continue;
            }

            if (c == '"')
            {
                inString = !inString;
                continue;
            }

            if (inString)
            {
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    #endregion

    #region Core streaming

    private async IAsyncEnumerable<string> PromptStreamingCoreAsync(
        string text,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await this.CreateAbortControllerAsync(cancellationToken);

        var bridge = new StreamingCallbackBridge();
        var bridgeRef = DotNetObjectReference.Create(bridge);

        try
        {
            // Fire-and-forget: beginStreaming drives chunk callbacks asynchronously from the JS side.
            // Errors arrive via OnError → channel completion; we do not await this call.
            var streamingTask = this.Module.InvokeAsync<object?>(
                "beginStreaming", CancellationToken.None, new object?[] { this.SessionRef, text, bridgeRef })
                .AsTask();

            // Observe faults so the channel always completes and ReadAllAsync never hangs.
            // OnError handles normal JS-side errors; this catches .NET-side faults (e.g. JSDisconnectedException).
            _ = streamingTask.ContinueWith(
                t => bridge.Writer.TryComplete(t.Exception?.InnerException ?? t.Exception),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted,
                TaskScheduler.Current);

            // When the token fires, signal JS to abort; JS calls OnError(AbortError) which closes
            // the channel with OperationCanceledException.
            using var cancellationRegistration = cancellationToken.Register(
                () => _ = this.AbortStreamingAsync());

            await foreach (var chunk in bridge.Reader.ReadAllAsync(CancellationToken.None))
            {
                yield return chunk;
            }
        }
        finally
        {
            // Abort handles early disposal (consumer stopped iterating without cancelling).
            // Calling abort after normal completion is safe — the JS WeakMap entry is already gone.
            try
            {
                await this.AbortStreamingAsync();
            }
            catch (ObjectDisposedException)
            {
                // Session was disposed mid-stream; nothing left to abort.
            }

            try
            {
                await this.UpdateContextUsageAsync(CancellationToken.None);
            }
            catch (JSException)
            {
                // Best-effort; don't let a context read failure surface from finally.
            }

            bridgeRef.Dispose();
            bridge.Dispose();
        }
    }

    #endregion

    private async Task UpdateContextUsageAsync(CancellationToken cancellationToken)
    {
        this.ContextUsage = await this.Module.InvokeAsync<int>(
            "getContextUsage", cancellationToken, new object?[] { this.SessionRef });
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (this.Disposed)
        {
            return;
        }

        this.Disposed = true;

        try
        {
            // Use InvokeAsync<object?> rather than InvokeVoidAsync — the latter is an extension
            // method and cannot be mocked. The JS destroySession() function has no meaningful
            // return value; we discard it.
            _ = await this.Module.InvokeAsync<object?>(
                "destroySession", CancellationToken.None, new object?[] { this.SessionRef });
        }
        catch (JSDisconnectedException)
        {
            // Browser navigated away; session is already gone.
        }
        catch (JSException)
        {
            // Best-effort destroy; VRAM will be reclaimed by the browser eventually.
        }

        await this.SessionRef.DisposeAsync();
    }

    private sealed record ToolDispatch(
        [property: JsonPropertyName("tool")] string Tool,
        [property: JsonPropertyName("parameters")] JsonElement Parameters);
}
