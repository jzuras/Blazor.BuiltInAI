using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Blazor.BuiltInAI.Bridge;
using Blazor.BuiltInAI.Bridge.Models;
using Blazor.BuiltInAI.Bridge.Models.OpenAi;
using Blazor.BuiltInAI.Bridge.Models.OpenAi.Responses;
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

// ── API request logger ────────────────────────────────────────────────────
// Logs every POST to /v1/ before the endpoint binder reads the body.
// Remove or gate behind a flag before shipping.

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/v1", StringComparison.OrdinalIgnoreCase) && ctx.Request.Method.Equals("POST", StringComparison.Ordinal))
    {
        ctx.Request.EnableBuffering();
        using var sr = new StreamReader(ctx.Request.Body, leaveOpen: true);
        var body = await sr.ReadToEndAsync();
        ctx.Request.Body.Position = 0;

        // Set to true to log API request/response lines — disabled by default to reduce noise.
        var logApi = false;
        if (logApi is true)
        {
            Console.WriteLine($"[API] --> {ctx.Request.Method} {ctx.Request.Path} ({body.Length} bytes)");
        }

        // Set to true to log the full request body — disabled by default because Codex sends ~50 KB per request.
        var logBody = false;
        if (logBody is true)
        {
            Console.WriteLine($"[API]     Body: {body}");
        }

        await next(ctx);

        if (logApi is true)
        {
            Console.WriteLine($"[API] <-- {ctx.Request.Path} {ctx.Response.StatusCode}");
        }
    }
    else
    {
        await next(ctx);
    }
});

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

// JSON options for Responses API SSE events — snake_case naming converts PascalCase anonymous
// type properties to the wire names required by the spec (response_id, item_id, etc.).
// Types with explicit [JsonPropertyName] attributes (ResponseBody, ResponseOutputItem, etc.)
// are unaffected: the attribute takes precedence over the naming policy.
var responseSseJsonOptions = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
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

// ── Session management ────────────────────────────────────────────────────

v1.MapPost("/session/reset", async (
    LocalAiBridgeService bridge,
    CancellationToken cancellationToken) =>
{
    if (bridge.State == BridgeState.Disconnected)
    {
        return Results.Problem(
            "The AI bridge is not connected. Open /bridge in Chrome to activate it.",
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    await bridge.RequestSessionResetAsync(cancellationToken);
    return Results.Ok(new { message = "Session destroyed and recreated. VRAM released." });
});

// ── Responses API ──────────────────────────────────────────────────────────

v1.MapPost("/responses", async (
    HttpContext ctx,
    ResponseRequest request,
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
        var streamFco = FindFunctionCallOutput(request.Input);
        if (streamFco.HasValue)
        {
            var streamCallId = streamFco.Value.TryGetProperty("call_id", out var scid)
                ? scid.GetString() ?? string.Empty : string.Empty;
            var streamOutput = streamFco.Value.TryGetProperty("output", out var soutp)
                ? soutp.GetString() ?? string.Empty : string.Empty;

            if (!bridge.TryGetContinuation(streamCallId, streamOutput, out var contReader))
            {
                return Results.Problem(
                    $"Tool session '{streamCallId}' has expired or was not found. Retry the original request.",
                    statusCode: StatusCodes.Status410Gone);
            }

            await StreamResponseContinuationAsync(ctx, contReader!, responseSseJsonOptions, cancellationToken);
            return Results.Empty;
        }

        // previous_response_id without function_call_output = multi-turn user message.
        // The Chrome AI session holds its own history; route as a normal request.
        await StreamResponseAsync(ctx, request, bridge, responseSseJsonOptions, cancellationToken);
        return Results.Empty;
    }

    // Detect tool-result continuation: input contains a function_call_output item.
    // previous_response_id alone means multi-turn conversation, not tool continuation.
    var fcoItem = FindFunctionCallOutput(request.Input);
    if (fcoItem.HasValue)
    {
        var callId = fcoItem.Value.TryGetProperty("call_id", out var cid)
            ? cid.GetString() ?? string.Empty : string.Empty;
        var toolOutput = fcoItem.Value.TryGetProperty("output", out var outp)
            ? outp.GetString() ?? string.Empty : string.Empty;

        if (!bridge.TryGetContinuation(callId, toolOutput, out var reader))
        {
            return Results.Problem(
                $"Tool session '{callId}' has expired or was not found. Retry the original request.",
                statusCode: StatusCodes.Status410Gone);
        }

        var sb = new StringBuilder();
        await foreach (var msg in reader!.ReadAllAsync(cancellationToken))
        {
            if (msg is TextChunk tc)
            {
                sb.Append(tc.Content);
            }
        }

        return Results.Ok(MakeResponseBody($"resp_{Guid.NewGuid():N}", "completed", [
            new ResponseOutputItem(
                Type: "message",
                Id: $"msg_{Guid.NewGuid():N}",
                Status: "completed",
                Role: "assistant",
                Content: [ResponseContentPart.OutputText( sb.ToString())]),
        ]));
    }

    try
    {
        var userPrompt = ExtractResponseInput(request.Input);
        var chatRequest = new ChatCompletionRequest(
            Model: request.Model,
            Messages: [new ChatMessage(Role: "user", Content: userPrompt)],
            Stream: false,
            Tools: MapResponseTools(request.Tools));

        var text = await bridge.RequestCompletionAsync(chatRequest, cancellationToken);

        return Results.Ok(MakeResponseBody($"resp_{Guid.NewGuid():N}", "completed", [
            new ResponseOutputItem(
                Type: "message",
                Id: $"msg_{Guid.NewGuid():N}",
                Status: "completed",
                Role: "assistant",
                Content: [ResponseContentPart.OutputText( text)]),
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

static ResponseBody MakeResponseBody(string id, string status, IReadOnlyList<ResponseOutputItem> output) =>
    new(
        Id: id,
        Object: "response",
        CreatedAt: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        Model: "chrome-ai",
        Status: status,
        Output: output,
        Usage: new ResponseUsage(0, 0, 0));

// Returns the user prompt string from a Responses API input field.
// A string value is returned as-is; an array is searched for the last role:"user" / type:"message" item.
static string ExtractResponseInput(JsonElement input)
{
    if (input.ValueKind == JsonValueKind.String)
    {
        return input.GetString() ?? string.Empty;
    }

    if (input.ValueKind == JsonValueKind.Array)
    {
        var lastUserText = string.Empty;
        foreach (var item in input.EnumerateArray())
        {
            if (!item.TryGetProperty("role", out var role)
                || !role.GetString()!.Equals("user", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Skip items whose type is explicitly set to something other than "message".
            if (item.TryGetProperty("type", out var type)
                && !type.GetString()!.Equals("message", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (item.TryGetProperty("content", out var content))
            {
                lastUserText = ExtractTextFromContent(content);
            }
        }
        return lastUserText;
    }

    return string.Empty;
}

// Extracts plain text from a content field that is either a string or a typed-block array.
// Handles both "content":"text" and "content":[{"type":"input_text","text":"..."},...].
static string ExtractTextFromContent(JsonElement content)
{
    if (content.ValueKind == JsonValueKind.String)
    {
        return content.GetString() ?? string.Empty;
    }

    if (content.ValueKind == JsonValueKind.Array)
    {
        var sb = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (block.TryGetProperty("type", out var t)
                && t.GetString()?.Equals("input_text", StringComparison.OrdinalIgnoreCase) is true
                && block.TryGetProperty("text", out var txt))
            {
                sb.Append(txt.GetString());
            }
        }
        return sb.ToString();
    }

    return string.Empty;
}

static async Task StreamResponseAsync(
    HttpContext ctx,
    ResponseRequest request,
    LocalAiBridgeService bridge,
    JsonSerializerOptions jsonOptions,
    CancellationToken cancellationToken)
{
    var respId = $"resp_{Guid.NewGuid():N}";
    var msgId = $"msg_{Guid.NewGuid():N}";
    var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";

    try
    {
        var userPrompt = ExtractResponseInput(request.Input);
        var chatRequest = new ChatCompletionRequest(
            Model: request.Model,
            Messages: [new ChatMessage(Role: "user", Content: userPrompt)],
            Stream: true,
            Tools: MapResponseTools(request.Tools));

        await WriteNamedSseEventAsync(ctx, "response.created",
            new { Type = "response.created", Response = new ResponseBody(respId, "response", created, "chrome-ai", "in_progress", [], new ResponseUsage(0, 0, 0)) },
            jsonOptions, cancellationToken);

        await WriteNamedSseEventAsync(ctx, "response.output_item.added",
            new { Type = "response.output_item.added", ResponseId = respId, OutputIndex = 0, Item = new ResponseOutputItem("message", msgId, Status: "in_progress", Role: "assistant", Content: []) },
            jsonOptions, cancellationToken);

        await WriteNamedSseEventAsync(ctx, "response.content_part.added",
            new { Type = "response.content_part.added", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Part = ResponseContentPart.OutputText( "") },
            jsonOptions, cancellationToken);

        var fullText = new StringBuilder();
        var toolCallEmitted = false;

        await foreach (var message in bridge.RequestStreamingAsync(chatRequest, cancellationToken))
        {
            if (message is TextChunk tc)
            {
                fullText.Append(tc.Content);
                await WriteNamedSseEventAsync(ctx, "response.output_text.delta",
                    new { Type = "response.output_text.delta", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Delta = tc.Content },
                    jsonOptions, cancellationToken);
            }
            else if (message is ToolCallRequest toolCall)
            {
                // Emit the function_call output item, then close this response.
                // The bridge channel stays alive; the client sends a second POST /v1/responses
                // with function_call_output, which StreamResponseContinuationAsync resumes.
                await WriteNamedSseEventAsync(ctx, "response.output_item.added",
                    new { Type = "response.output_item.added", ResponseId = respId, OutputIndex = 0, Item = new ResponseOutputItem("function_call", toolCall.CallId, Status: "in_progress", CallId: toolCall.CallId, Name: toolCall.ToolName, Arguments: "") },
                    jsonOptions, cancellationToken);

                await WriteNamedSseEventAsync(ctx, "response.function_call_arguments.delta",
                    new { Type = "response.function_call_arguments.delta", ResponseId = respId, ItemId = toolCall.CallId, OutputIndex = 0, Delta = toolCall.ArgsJson },
                    jsonOptions, cancellationToken);

                await WriteNamedSseEventAsync(ctx, "response.function_call_arguments.done",
                    new { Type = "response.function_call_arguments.done", ResponseId = respId, ItemId = toolCall.CallId, OutputIndex = 0, Arguments = toolCall.ArgsJson },
                    jsonOptions, cancellationToken);

                await WriteNamedSseEventAsync(ctx, "response.output_item.done",
                    new { Type = "response.output_item.done", ResponseId = respId, OutputIndex = 0, Item = new ResponseOutputItem("function_call", toolCall.CallId, Status: "completed", CallId: toolCall.CallId, Name: toolCall.ToolName, Arguments: toolCall.ArgsJson) },
                    jsonOptions, cancellationToken);

                await WriteNamedSseEventAsync(ctx, "response.completed",
                    new
                    {
                        Type = "response.completed",
                        Response = MakeResponseBody(respId, "requires_action", [
                            new ResponseOutputItem("function_call", toolCall.CallId, Status: "completed", CallId: toolCall.CallId, Name: toolCall.ToolName, Arguments: toolCall.ArgsJson),
                        ]),
                    },
                    jsonOptions, cancellationToken);

                toolCallEmitted = true;
                break;
            }
        }

        if (!toolCallEmitted)
        {
            var text = fullText.ToString();

            await WriteNamedSseEventAsync(ctx, "response.output_text.done",
                new { Type = "response.output_text.done", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Text = text },
                jsonOptions, cancellationToken);

            await WriteNamedSseEventAsync(ctx, "response.content_part.done",
                new { Type = "response.content_part.done", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Part = ResponseContentPart.OutputText( text) },
                jsonOptions, cancellationToken);

            await WriteNamedSseEventAsync(ctx, "response.output_item.done",
                new
                {
                    Type = "response.output_item.done",
                    ResponseId = respId,
                    OutputIndex = 0,
                    Item = new ResponseOutputItem("message", msgId, Status: "completed", Role: "assistant",
                        Content: [ResponseContentPart.OutputText( text)]),
                },
                jsonOptions, cancellationToken);

            await WriteNamedSseEventAsync(ctx, "response.completed",
                new
                {
                    Type = "response.completed",
                    EndTurn = true,
                    Response = MakeResponseBody(respId, "completed", [
                        new ResponseOutputItem("message", msgId, Status: "completed", Role: "assistant",
                            Content: [ResponseContentPart.OutputText( text)]),
                    ]),
                },
                jsonOptions, cancellationToken);
        }
    }
    catch (OperationCanceledException)
    {
        // Client disconnected — nothing to write.
    }
    catch (Exception ex)
    {
        await ctx.Response.WriteAsync($"event: error\ndata: {{\"error\":\"{ex.Message}\"}}\n\n", cancellationToken);
    }

    await ctx.Response.Body.FlushAsync(cancellationToken);
}

static async Task StreamResponseContinuationAsync(
    HttpContext ctx,
    ChannelReader<BridgeMessage> reader,
    JsonSerializerOptions jsonOptions,
    CancellationToken cancellationToken)
{
    var respId = $"resp_{Guid.NewGuid():N}";
    var msgId = $"msg_{Guid.NewGuid():N}";
    var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    ctx.Response.ContentType = "text/event-stream";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers.Connection = "keep-alive";

    try
    {
        await WriteNamedSseEventAsync(ctx, "response.created",
            new { Type = "response.created", Response = new ResponseBody(respId, "response", created, "chrome-ai", "in_progress", [], new ResponseUsage(0, 0, 0)) },
            jsonOptions, cancellationToken);

        await WriteNamedSseEventAsync(ctx, "response.output_item.added",
            new { Type = "response.output_item.added", ResponseId = respId, OutputIndex = 0, Item = new ResponseOutputItem("message", msgId, Status: "in_progress", Role: "assistant", Content: []) },
            jsonOptions, cancellationToken);

        await WriteNamedSseEventAsync(ctx, "response.content_part.added",
            new { Type = "response.content_part.added", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Part = ResponseContentPart.OutputText( "") },
            jsonOptions, cancellationToken);

        var fullText = new StringBuilder();

        await foreach (var message in reader.ReadAllAsync(cancellationToken))
        {
            if (message is TextChunk tc)
            {
                fullText.Append(tc.Content);
                await WriteNamedSseEventAsync(ctx, "response.output_text.delta",
                    new { Type = "response.output_text.delta", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Delta = tc.Content },
                    jsonOptions, cancellationToken);
            }
        }

        var text = fullText.ToString();

        await WriteNamedSseEventAsync(ctx, "response.output_text.done",
            new { Type = "response.output_text.done", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Text = text },
            jsonOptions, cancellationToken);

        await WriteNamedSseEventAsync(ctx, "response.content_part.done",
            new { Type = "response.content_part.done", ResponseId = respId, ItemId = msgId, OutputIndex = 0, ContentIndex = 0, Part = ResponseContentPart.OutputText( text) },
            jsonOptions, cancellationToken);

        await WriteNamedSseEventAsync(ctx, "response.output_item.done",
            new
            {
                Type = "response.output_item.done",
                ResponseId = respId,
                OutputIndex = 0,
                Item = new ResponseOutputItem("message", msgId, Status: "completed", Role: "assistant",
                    Content: [ResponseContentPart.OutputText( text)]),
            },
            jsonOptions, cancellationToken);

        await WriteNamedSseEventAsync(ctx, "response.completed",
            new
            {
                Type = "response.completed",
                EndTurn = true,
                Response = MakeResponseBody(respId, "completed", [
                    new ResponseOutputItem("message", msgId, Status: "completed", Role: "assistant",
                        Content: [ResponseContentPart.OutputText( text)]),
                ]),
            },
            jsonOptions, cancellationToken);
    }
    catch (OperationCanceledException)
    {
        // Client disconnected — nothing to write.
    }
    catch (Exception ex)
    {
        await ctx.Response.WriteAsync($"event: error\ndata: {{\"error\":\"{ex.Message}\"}}\n\n", cancellationToken);
    }

    await ctx.Response.Body.FlushAsync(cancellationToken);
}

static async Task WriteNamedSseEventAsync(
    HttpContext ctx,
    string eventName,
    object data,
    JsonSerializerOptions jsonOptions,
    CancellationToken cancellationToken)
{
    var json = JsonSerializer.Serialize(data, jsonOptions);
    await ctx.Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken);
    await ctx.Response.Body.FlushAsync(cancellationToken);
}

// Maps Responses API tool definitions (flat) to Chat Completions format (function-nested).
// Silently drops any non-function tool types (hosted tools the bridge cannot implement).
static IReadOnlyList<OpenAiTool>? MapResponseTools(IReadOnlyList<ResponseTool>? tools)
{
    if (tools is null or { Count: 0 })
    {
        return null;
    }

    var mapped = tools
        .Where(t => t.Type.Equals("function", StringComparison.OrdinalIgnoreCase))
        .Select(t => new OpenAiTool(
            Type: "function",
            Function: new OpenAiFunction(
                Name: t.Name,
                Description: t.Description ?? string.Empty,
                Parameters: t.Parameters)))
        .ToList();

    return mapped.Count > 0 ? mapped : null;
}

// Returns the first function_call_output item from a Responses API input array, or null if not present.
static JsonElement? FindFunctionCallOutput(JsonElement input)
{
    if (input.ValueKind != JsonValueKind.Array)
    {
        return null;
    }

    foreach (var item in input.EnumerateArray())
    {
        if (item.TryGetProperty("type", out var t)
            && t.GetString()?.Equals("function_call_output", StringComparison.OrdinalIgnoreCase) is true)
        {
            return item;
        }
    }

    return null;
}

await app.RunAsync();
