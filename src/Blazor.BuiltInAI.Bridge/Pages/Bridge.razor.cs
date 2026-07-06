using Blazor.BuiltInAI.Abstractions;
using Blazor.BuiltInAI.Bridge.Models;
using Blazor.BuiltInAI.Bridge.Models.OpenAi;
using Blazor.BuiltInAI.Exceptions;
using Blazor.BuiltInAI.Models;
using Microsoft.JSInterop;

namespace Blazor.BuiltInAI.Bridge.Pages;

/// <summary>
/// Blazor Server component that maintains a persistent AI session and pumps
/// completion requests from <see cref="Services.LocalAiBridgeService"/> to
/// <c>window.LanguageModel</c> via JS interop.
/// Must remain open in a browser tab for the OpenAI-compatible API to function.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Performance", "CA1515:Consider making public types internal",
    Justification = "Blazor component — accessibility is controlled by the Blazor-generated partial class.")]
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Naming", "CA1724:Type names should not match namespaces",
    Justification = "Component is named for its route (/bridge); namespace conflict is a consequence of project naming.")]
partial class Bridge : IAsyncDisposable
{
    #region State

    // Set to true to log bridge routing decisions per request — disabled by default to reduce noise.
    private static readonly bool LogRequests = false;

    private IAiLanguageModelSession? Session { get; set; }
    private CancellationTokenSource Cts { get; set; } = new();
    private Task PumpTask { get; set; } = Task.CompletedTask;
    private int RequestCount { get; set; }
    private string Status { get; set; } = "Not started.";
    private string? Error { get; set; }

    private string AlertClass => this.BridgeService.State switch
    {
        BridgeState.Ready or BridgeState.Busy => "alert-success",
        _                                      => "alert-warning",
    };

    #endregion

    #region Lifecycle

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        this.Status = "Connecting to local AI...";
        this.StateHasChanged();

        try
        {
            this.Session = await this.AiService.CreateSessionAsync(
                cancellationToken: this.Cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (AiUnavailableException ex)
        {
            this.Error = ex.Message.Length > 0 ? ex.Message : "AI unavailable on this device.";
            this.Status = "Connection failed.";
            this.StateHasChanged();
            return;
        }
        catch (Exception ex)
        {
            this.Error = $"Failed to create AI session: {ex.Message}";
            this.Status = "Connection failed.";
            this.StateHasChanged();
            return;
        }

        this.BridgeService.State = BridgeState.Ready;
        this.Status = "Connected — ready to serve requests.";
        this.StateHasChanged();

        this.PumpTask = this.PumpAsync(this.Cts.Token);
    }

    /// <inheritdoc />
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Usage", "VSTHRD003:Avoid awaiting foreign Tasks",
        Justification = "PumpTask is started within this component's OnAfterRenderAsync on the Blazor sync context; awaiting it here is safe.")]
    public async ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        this.BridgeService.State = BridgeState.Disconnected;

        await this.Cts.CancelAsync();
        this.Cts.Dispose();

        try
        {
            await this.PumpTask;
        }
        catch
        {
            // All exceptions are handled inside PumpAsync.
        }

        if (this.Session is not null)
        {
            await SafeDisposeSessionAsync(this.Session);
        }
    }

    #endregion

    #region Pump

    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var pending in this.BridgeService.Reader.ReadAllAsync(cancellationToken))
            {
                await this.InvokeAsync(() =>
                {
                    this.BridgeService.State = BridgeState.Busy;
                    this.StateHasChanged();
                });

                switch (pending)
                {
                    case ResetSessionCompletion rsc:
                        await this.RecreateSessionAsync(cancellationToken);
                        rsc.Tcs.TrySetResult(string.Empty);
                        break;
                    case NonStreamingCompletion nsc:
                        await this.HandleNonStreamingAsync(nsc, cancellationToken);
                        break;
                    case StreamingCompletion sc:
                        await this.HandleStreamingAsync(sc, cancellationToken);
                        break;
                }

                await this.InvokeAsync(() =>
                {
                    this.RequestCount++;
                    this.BridgeService.State = BridgeState.Ready;
                    this.StateHasChanged();
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown — component is being disposed.
        }
        catch (Exception ex)
        {
            await this.InvokeAsync(() =>
            {
                this.Error = $"Bridge error: {ex.Message}";
                this.BridgeService.State = BridgeState.Disconnected;
                this.StateHasChanged();
            });
        }
    }

    #endregion

    #region Request handlers

    private async Task HandleNonStreamingAsync(
        NonStreamingCompletion pending,
        CancellationToken cancellationToken)
    {
        if (this.Session is null)
        {
            pending.Tcs.TrySetException(new InvalidOperationException("No AI session available."));
            return;
        }

        try
        {
            var prompt = ExtractLastUserMessage(pending.Request);
            var result = await this.Session.PromptAsync(prompt, cancellationToken);
            pending.Tcs.TrySetResult(result);
        }
        catch (OperationCanceledException)
        {
            pending.Tcs.TrySetCanceled(cancellationToken);
            throw;
        }
        catch (AiContextOverflowException)
        {
            await this.RecreateSessionAsync(cancellationToken);
            pending.Tcs.TrySetException(
                new InvalidOperationException(
                    "Context window full — session reset. Retry your request."));
        }
        catch (Exception ex)
        {
            pending.Tcs.TrySetException(ex);
        }
    }

    private async Task HandleStreamingAsync(
        StreamingCompletion pending,
        CancellationToken cancellationToken)
    {
        // Link the bridge shutdown token with the per-request HTTP-disconnect token so that
        // either signal stops generation. The linked token is passed into all AI calls.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, pending.RequestCancelled);

        if (pending.Request.Tools is { Count: > 0 })
        {
            if (LogRequests)
            {
                var toolNames = string.Join(", ", pending.Request.Tools.Select(t => t.Function.Name));
                Console.WriteLine($"[Bridge] TOOL path — {pending.Request.Tools.Count} tool(s): [{toolNames}], persistent session");
            }
            try
            {
                await this.HandleToolStreamingAsync(pending, linked.Token);
            }
            catch (OperationCanceledException) when (
                pending.RequestCancelled.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                // HTTP client disconnected during tool streaming — stop cleanly, keep pump alive.
                if (LogRequests) { Console.WriteLine("[Bridge] Client disconnected — stopped tool generation."); }
            }
            return;
        }

        if (this.Session is null)
        {
            pending.Writer.TryComplete(
                new InvalidOperationException("No AI session available."));
            return;
        }

        try
        {
            var prompt = ExtractLastUserMessage(pending.Request);
            if (LogRequests)
            {
                Console.WriteLine($"[Bridge] REGULAR path — persistent session, ctx={this.Session.ContextUsage}/{this.Session.ContextWindow}");
                Console.WriteLine($"[Bridge] Prompt: \"{prompt}\"");
            }
            await foreach (var chunk in this.Session.PromptStreamingAsync(prompt, linked.Token))
            {
                pending.Writer.TryWrite(new TextChunk(chunk));
            }

            if (LogRequests) { Console.WriteLine($"[Bridge] REGULAR path done — ctx={this.Session.ContextUsage}/{this.Session.ContextWindow}"); }
            pending.Writer.TryComplete();
        }
        catch (OperationCanceledException) when (
            pending.RequestCancelled.IsCancellationRequested &&
            !cancellationToken.IsCancellationRequested)
        {
            // HTTP client disconnected — stop cleanly, keep pump alive.
            if (LogRequests) { Console.WriteLine("[Bridge] Client disconnected — stopped generation."); }
            pending.Writer.TryComplete(new OperationCanceledException());
        }
        catch (OperationCanceledException)
        {
            // Bridge is shutting down — propagate so PumpAsync exits cleanly.
            pending.Writer.TryComplete(new OperationCanceledException());
            throw;
        }
        catch (AiContextOverflowException)
        {
            await this.RecreateSessionAsync(cancellationToken);
            pending.Writer.TryComplete(
                new InvalidOperationException(
                    "Context window full — session reset. Retry your request."));
        }
        catch (Exception ex)
        {
            pending.Writer.TryComplete(ex);
        }
    }

    /// <summary>
    /// Handles a streaming request that includes tools. Maps the OpenAI tool definitions to
    /// <see cref="AiLanguageModelTool"/> instances whose <see cref="AiLanguageModelTool.Execute"/>
    /// delegates relay tool calls to the client and await the result via
    /// <see cref="Services.LocalAiBridgeService"/>. Runs on the persistent session so conversation
    /// history is preserved across requests.
    /// </summary>
    private async Task HandleToolStreamingAsync(
        StreamingCompletion pending,
        CancellationToken cancellationToken)
    {
        if (this.Session is null)
        {
            pending.Writer.TryComplete(new InvalidOperationException("No AI session available."));
            return;
        }

        var prompt = ExtractLastUserMessage(pending.Request);

        var mappedTools = pending.Request.Tools!.Select(t =>
        {
            var funcName = t.Function.Name;
            var inputSchema = t.Function.Parameters.Clone();

            return new AiLanguageModelTool
            {
                Name        = funcName,
                Description = t.Function.Description,
                InputSchema = inputSchema,
                Execute     = async args =>
                {
                    var callId   = $"call_{Guid.NewGuid():N}";
                    var argsJson = args.GetRawText();

                    // Register before writing to the channel — the endpoint closes the first
                    // response immediately after processing the ToolCallRequest, and the second
                    // request must be able to look up the session the moment it arrives.
                    var tcs = this.BridgeService.RegisterToolSession(callId, pending.Reader);
                    pending.Writer.TryWrite(new ToolCallRequest(callId, funcName, argsJson));

                    try
                    {
                        return await tcs.Task.WaitAsync(
                            Services.LocalAiBridgeService.ToolResultTimeout, cancellationToken);
                    }
                    catch (TimeoutException)
                    {
                        this.BridgeService.RemoveToolSession(callId);
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        this.BridgeService.RemoveToolSession(callId);
                        throw;
                    }
                },
            };
        }).ToList();

        try
        {
            await foreach (var chunk in this.Session.PromptStreamingAsync(prompt, mappedTools, cancellationToken))
            {
                pending.Writer.TryWrite(new TextChunk(chunk));
            }

            pending.Writer.TryComplete();
        }
        catch (OperationCanceledException)
        {
            pending.Writer.TryComplete(new OperationCanceledException());
            throw;
        }
        catch (AiContextOverflowException)
        {
            await this.RecreateSessionAsync(cancellationToken);
            pending.Writer.TryComplete(
                new InvalidOperationException(
                    "Context window full — session reset. Retry your request."));
        }
        catch (Exception ex)
        {
            pending.Writer.TryComplete(ex);
        }
    }

    #endregion

    #region Helpers

    private async Task RecreateSessionAsync(CancellationToken cancellationToken)
    {
        if (this.Session is not null)
        {
            await this.Session.DisposeAsync();
            this.Session = null;
        }

        try
        {
            this.Session = await this.AiService.CreateSessionAsync(
                cancellationToken: cancellationToken);
            await this.InvokeAsync(() =>
            {
                this.Error = null;
                this.StateHasChanged();
            });
        }
        catch (Exception ex)
        {
            await this.InvokeAsync(() =>
            {
                this.Error = $"Session recreation failed: {ex.Message}";
                this.StateHasChanged();
            });
        }
    }

    /// <summary>Disposes a session, ignoring <see cref="JSDisconnectedException"/> on circuit loss.</summary>
    private static async Task SafeDisposeSessionAsync(IAiLanguageModelSession session)
    {
        try
        {
            await session.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // Circuit already gone — session reference is invalid.
        }
    }

    /// <summary>
    /// Returns the content of the last user-role message in the request.
    /// OpenAI clients always send the full conversation history; we send only the
    /// newest user turn to the AI session and rely on its built-in history.
    /// </summary>
    private static string ExtractLastUserMessage(ChatCompletionRequest request)
    {
        for (var i = request.Messages.Count - 1; i >= 0; i--)
        {
            if (request.Messages[i].Role.Equals("user", StringComparison.OrdinalIgnoreCase))
            {
                return request.Messages[i].Content ?? string.Empty;
            }
        }

        return request.Messages.Count > 0
            ? request.Messages[^1].Content ?? string.Empty
            : string.Empty;
    }

    #endregion
}
