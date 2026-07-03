using System.Text.Json;
using System.Text.Json.Serialization;
using Blazor.BuiltInAI.Bridge;
using Blazor.BuiltInAI.Bridge.Models;
using Blazor.BuiltInAI.Bridge.Models.OpenAi;
using Blazor.BuiltInAI.Bridge.Services;
using Blazor.BuiltInAI.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

// Default is 30 s — the open /bridge tab holds a Blazor Server SignalR WebSocket that the
// browser never closes when the server shuts down. 5 s is enough for in-flight requests to
// drain while keeping Ctrl+C responsive.
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(5));

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddBuiltInAI();
builder.Services.AddSingleton<LocalAiBridgeService>();

var app = builder.Build();

app.UseStaticFiles();
app.UseAntiforgery();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// ── OpenAI-compatible API ──────────────────────────────────────────────────

var v1 = app.MapGroup("/v1");

v1.MapGet("/models", () =>
{
    var model = new ModelInfo(
        Id: "chrome-ai",
        Object: "model",
        Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        OwnedBy: "local");
    return Results.Ok(new ModelListResponse(Object: "list", Data: [model]));
});

// Shared JSON options for SSE chunk serialization — snake_case via [JsonPropertyName],
// no extra indentation, omit nulls so finish_reason only appears on the final chunk.
var sseJsonOptions = new JsonSerializerOptions
{
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
};

v1.MapPost("/chat/completions", async (
    HttpContext ctx,
    ChatCompletionRequest request,
    LocalAiBridgeService bridge,
    CancellationToken cancellationToken) =>
{
    if (bridge.State == BridgeState.Disconnected)
    {
        return Results.Problem(
            "The AI bridge is not connected. Open /bridge in Chrome to activate it.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (request.Stream)
    {
        // A tool result continuation has a role:"tool" message with a tool_call_id.
        var toolResultMsg = request.Messages.FirstOrDefault(
            m => m.Role.Equals("tool", StringComparison.OrdinalIgnoreCase)
              && m.ToolCallId is not null);

        if (toolResultMsg is not null)
        {
            await StreamContinuationAsync(
                ctx, toolResultMsg.ToolCallId!, toolResultMsg.Content ?? string.Empty,
                bridge, sseJsonOptions, cancellationToken);
        }
        else
        {
            await StreamCompletionAsync(ctx, request, bridge, sseJsonOptions, cancellationToken);
        }

        return Results.Empty;
    }

    try
    {
        var text = await bridge.RequestCompletionAsync(request, cancellationToken);

        return Results.Ok(new ChatCompletionResponse(
            Id: $"chatcmpl-{Guid.NewGuid():N}",
            Object: "chat.completion",
            Created: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Model: "chrome-ai",
            Choices:
            [
                new ChatChoice(
                    Index: 0,
                    Message: new ChatMessage(Role: "assistant", Content: text),
                    FinishReason: "stop"),
            ]));
    }
    catch (TimeoutException)
    {
        return Results.Problem(
            "The AI session did not respond within the timeout period.",
            statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (OperationCanceledException)
    {
        return Results.Problem("The request was cancelled.", statusCode: 499);
    }
    catch (Exception ex)
    {
        return Results.Problem(ex.Message, statusCode: StatusCodes.Status500InternalServerError);
    }
});

static async Task StreamCompletionAsync(
    HttpContext ctx,
    ChatCompletionRequest request,
    LocalAiBridgeService bridge,
    JsonSerializerOptions jsonOptions,
    CancellationToken cancellationToken)
{
    var id = $"chatcmpl-{Guid.NewGuid():N}";
    var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";

    try
    {
        // First text chunk carries the role; subsequent text chunks carry content only.
        var firstTextChunk = true;
        var toolCallEmitted = false;

        await foreach (var message in bridge.RequestStreamingAsync(request, cancellationToken))
        {
            switch (message)
            {
                case TextChunk textChunk:
                    await WriteSseEventAsync(ctx, MakeChunk(id, created,
                        new ChunkChoice(0,
                            new ChunkDelta(firstTextChunk ? "assistant" : null, textChunk.Content),
                            null)),
                        jsonOptions, cancellationToken);
                    firstTextChunk = false;
                    break;

                case ToolCallRequest toolCall:
                    // Emit the tool call delta, then close this response with finish_reason:
                    // tool_calls. The bridge component's channel stays alive — the client
                    // sends a new POST /chat/completions with the tool result, which is routed
                    // to StreamContinuationAsync to read the model's final answer.
                    await WriteSseEventAsync(ctx, MakeChunk(id, created,
                        new ChunkChoice(0,
                            new ChunkDelta(null, null, [
                                new OpenAiToolCall(toolCall.CallId, "function",
                                    new OpenAiToolCallFunction(toolCall.ToolName, toolCall.ArgsJson)),
                            ]),
                            null)),
                        jsonOptions, cancellationToken);
                    await WriteSseEventAsync(ctx,
                        MakeChunk(id, created, new ChunkChoice(0, new ChunkDelta(null, null), "tool_calls")),
                        jsonOptions, cancellationToken);
                    toolCallEmitted = true;
                    break;
            }

            if (toolCallEmitted)
            {
                break;
            }
        }

        if (!toolCallEmitted)
        {
            await WriteSseEventAsync(ctx,
                MakeChunk(id, created, new ChunkChoice(0, new ChunkDelta(null, null), "stop")),
                jsonOptions, cancellationToken);
        }

        await ctx.Response.WriteAsync("data: [DONE]\n\n", cancellationToken);
    }
    catch (OperationCanceledException)
    {
        // Client disconnected — nothing to write.
    }
    catch (Exception ex)
    {
        // Best-effort error event; client may have already received partial content.
        await ctx.Response.WriteAsync($"data: {{\"error\":\"{ex.Message}\"}}\n\n", cancellationToken);
    }

    await ctx.Response.Body.FlushAsync(cancellationToken);
}

static async Task StreamContinuationAsync(
    HttpContext ctx,
    string callId,
    string toolResult,
    LocalAiBridgeService bridge,
    JsonSerializerOptions jsonOptions,
    CancellationToken cancellationToken)
{
    if (!bridge.TryGetContinuation(callId, toolResult, out var reader))
    {
        ctx.Response.StatusCode = StatusCodes.Status410Gone;
        await ctx.Response.WriteAsync(
            $"Tool session '{callId}' has expired or was not found. Retry the original request.",
            cancellationToken);
        return;
    }

    var id = $"chatcmpl-{Guid.NewGuid():N}";
    var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";

    try
    {
        var firstChunk = true;
        await foreach (var message in reader!.ReadAllAsync(cancellationToken))
        {
            if (message is TextChunk textChunk)
            {
                await WriteSseEventAsync(ctx, MakeChunk(id, created,
                    new ChunkChoice(0,
                        new ChunkDelta(firstChunk ? "assistant" : null, textChunk.Content),
                        null)),
                    jsonOptions, cancellationToken);
                firstChunk = false;
            }
        }

        await WriteSseEventAsync(ctx,
            MakeChunk(id, created, new ChunkChoice(0, new ChunkDelta(null, null), "stop")),
            jsonOptions, cancellationToken);
        await ctx.Response.WriteAsync("data: [DONE]\n\n", cancellationToken);
    }
    catch (OperationCanceledException)
    {
        // Client disconnected.
    }
    catch (Exception ex)
    {
        await ctx.Response.WriteAsync($"data: {{\"error\":\"{ex.Message}\"}}\n\n", cancellationToken);
    }

    await ctx.Response.Body.FlushAsync(cancellationToken);
}

static ChatCompletionChunk MakeChunk(string id, long created, ChunkChoice choice) =>
    new(id, "chat.completion.chunk", created, "chrome-ai", [choice]);

static async Task WriteSseEventAsync(
    HttpContext ctx,
    ChatCompletionChunk chunk,
    JsonSerializerOptions jsonOptions,
    CancellationToken cancellationToken)
{
    var json = JsonSerializer.Serialize(chunk, jsonOptions);
    await ctx.Response.WriteAsync($"data: {json}\n\n", cancellationToken);
    await ctx.Response.Body.FlushAsync(cancellationToken);
}

await app.RunAsync();
