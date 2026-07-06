# Blazor.BuiltInAI

A Blazor WebAssembly wrapper for the [Chrome built-in Prompt API](https://developer.chrome.com/docs/ai/prompt-api) —
the W3C Language Model API that lets you call the browser's on-device AI model directly from .NET without a server
round-trip, API key, or cloud cost.

---

## API Status and Compatibility

The Chrome Prompt API was promoted to **stable** status in May 2026 and is available in **Chrome 148 and later**.
However, the underlying W3C specification remains under active development, and breaking changes can occur in future
Chrome releases. **This library targets Chrome 148.** It will continue to work until the browser API changes — there
is no known date or version for when that may happen.

> Check whether your device and Chrome version support the API by calling `GetAvailabilityAsync()` at runtime (see
> [Quick Start](#quick-start)).

---

## Prerequisites

- Chrome 148 or later
- Blazor WebAssembly (.NET 10)
- A device that supports Chrome's on-device model (not all hardware qualifies — the API reports this at runtime)

---

## Installation

Clone the repo and add a project reference:

```xml
<ProjectReference Include="../Blazor.BuiltInAI/src/Blazor.BuiltInAI/Blazor.BuiltInAI.csproj" />
```

Register the service in `Program.cs`:

```csharp
builder.Services.AddBuiltInAI();
```

This registers `IAiLanguageModelService` as a scoped service — one instance per Blazor component tree.

---

## Quick Start

### 1. Check availability

Before creating a session, check whether the model is available on the current device:

```csharp
@inject IAiLanguageModelService AiService

var availability = await AiService.GetAvailabilityAsync();

switch (availability)
{
    case AiAvailability.Available:
        // Model ready — create a session immediately
        break;

    case AiAvailability.Downloadable or AiAvailability.Downloading:
        // Model not yet downloaded — prompt user before downloading (~4 GB)
        break;

    case AiAvailability.Unavailable:
        // Device or browser does not support the API
        break;
}
```

### 2. Create a session and prompt

```csharp
await using var session = await AiService.CreateSessionAsync(
    new AiSessionOptions
    {
        InitialPrompts = [AiInitialPrompt.System("You are a helpful assistant.")],
        ExpectedOutputs = [new AiExpectedOutput { Type = "text", Languages = ["en"] }],
    });

var response = await session.PromptAsync("What is Blazor?");
```

### 3. Stream the response

Each chunk from `PromptStreamingAsync` is a **delta** — append it to accumulate the full response:

```csharp
var accumulated = string.Empty;

await foreach (var chunk in session.PromptStreamingAsync("Tell me a joke"))
{
    accumulated += chunk;
    StateHasChanged(); // update UI as chunks arrive
}
```

### 4. Cancel streaming

Pass a `CancellationToken` and catch `OperationCanceledException`:

```csharp
var cts = new CancellationTokenSource();

// Wire to a "Stop" button:
// stopButton.onclick = async () => await cts.CancelAsync();

try
{
    await foreach (var chunk in session.PromptStreamingAsync("Tell me a story", cts.Token))
    {
        accumulated += chunk;
        StateHasChanged();
    }
}
catch (OperationCanceledException)
{
    // Normal — streaming was cancelled by the user or by disposal
}
```

---

## Download Progress

The first `CreateSessionAsync` call may trigger a one-time model download. Track progress with
`IProgress<AiDownloadProgress>`:

```csharp
var progress = new Progress<AiDownloadProgress>(p =>
{
    downloadPercent = (int)p.Loaded; // 0–100
    StateHasChanged();
});

var session = await AiService.CreateSessionAsync(options, progress);
```

> **Heads-up:** Progress often stalls between roughly 70–90%. This is Chrome's silent decompression phase and is
> completely normal. The API does not alert on this state change, but will do so when the model is ready.

---

## Tool Calling

Chrome 148 does not yet ship the W3C native tool-calling API. This library implements a
`responseConstraint` workaround: routing runs internally on a cloned session, and the final
answer is returned to the caller normally. Two patterns are available.

### Streaming with tools (interactive chat)

For multi-turn chat, declare tools on `AiSessionOptions`. Every call to `PromptStreamingAsync`
then routes automatically — the call site is identical to toolless streaming:

```csharp
var session = await AiService.CreateSessionAsync(new AiSessionOptions
{
    InitialPrompts = [AiInitialPrompt.System("You are a helpful assistant.")],
    Tools =
    [
        new AiLanguageModelTool
        {
            Name        = "GetWeather",
            Description = "Returns current weather conditions for a city.",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type       = "object",
                properties = new { city = new { type = "string" } },
                required   = new[] { "city" }
            }),
            Execute = async args =>
            {
                var city = args.GetProperty("city").GetString()!;
                // Replace with a real weather API call
                return $"Sunny, 22°C in {city}";
            }
        }
    ]
});

// Identical to toolless streaming — routing is invisible to the caller.
await foreach (var chunk in session.PromptStreamingAsync("What's the weather in Paris?"))
{
    accumulated += chunk;
    StateHasChanged();
}
```

Only the clean user → answer exchange enters the session history; routing turns are never
visible in multi-turn context. Multiple tools are supported — declare them all in the `Tools`
list and the library routes to the appropriate one.

### One-shot non-streaming dispatch

For a single call where streaming and session history are not needed, implement
`IAiToolDescriptor` and use `PromptWithToolsAsync`:

```csharp
private sealed class WeatherTool : IAiToolDescriptor
{
    public string Name          => "GetWeather";
    public string Description   => "Returns current weather conditions for a city.";
    public Type   ParameterType => typeof(WeatherQuery);

    public Task<string> InvokeAsync(object parameters, CancellationToken cancellationToken)
    {
        var query = (WeatherQuery)parameters;
        // Replace with a real weather API call
        return Task.FromResult($"Sunny, 22°C in {query.City}");
    }
}

private sealed record WeatherQuery(string City);
```

```csharp
var answer = await session.PromptWithToolsAsync<string>(
    "What's the weather in Paris?",
    [new WeatherTool()]);

// answer = "It is currently sunny and 22°C in Paris."
```

Multiple tools are supported — pass them all in the array.

> **Note:** Both patterns are workarounds (AKA kludges) until the W3C native tool-calling API
> ships in Chrome.

---

## Context Window

Monitor how much of the context window has been consumed after each prompt:

```csharp
var usedPct = (double)session.ContextUsage / session.ContextWindow * 100;
Console.WriteLine($"Context: {session.ContextUsage} / {session.ContextWindow} ({usedPct:F0}%)");
```

When the context window is full, `PromptAsync` and `PromptStreamingAsync` throw `AiContextOverflowException`.
Dispose the session and create a new one to continue:

```csharp
catch (AiContextOverflowException)
{
    await session.DisposeAsync();
    session = await AiService.CreateSessionAsync(options);
}
```

---

## Error Handling Reference

| Exception | When it occurs |
|---|---|
| `AiUnavailableException` | Device or browser does not support the API, or model not available |
| `AiContextOverflowException` | Context window exceeded — dispose and create a new session |
| `AiQuotaExceededException` | Browser-level quota exceeded |
| `AiOperationException` | Other JS-side errors (base class for all library exceptions) |
| `OperationCanceledException` | Streaming cancelled via `CancellationToken` |

---

## Session Lifecycle

Sessions hold GPU/VRAM resources. **Always dispose sessions when done** — failing to do so leaks model memory.

```csharp
// Preferred: automatic disposal via await using
await using var session = await AiService.CreateSessionAsync(options);

// When session lifetime spans multiple component events (e.g., multi-turn chat):
private IAiLanguageModelSession? _session;

// Create once, reuse across turns:
_session = await AiService.CreateSessionAsync(options);

// Dispose when the component is torn down or on "New Conversation":
if (_session is not null)
{
    await _session.DisposeAsync();
    _session = null;
}
```

---

## NOT PRODUCTION READY!

This library is an early prototype targeting the initial stable release of the Chrome Prompt API. Useful to see what can be done with the API from Blazor,
for testing and demo purposes only.

---

## Copyright and License

### Code

Copyright (©) Jzuras

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
GNU General Public License for more details.

## Trademarks

All trademarks are the property of their respective owners.
Any trademarks used in this project are used in a purely descriptive manner and to state compatibility.
