# Blazor.BuiltInAI.Bridge

A local OpenAI-compatible REST API backed by Chrome's on-device AI — the same model
that powers the `Blazor.BuiltInAI` library.

Point any OpenAI client (curl, Cursor, VS Code extensions) at `http://localhost:5200/v1`
and it talks to the model running inside your browser, with no cloud, no API key, and no
inference cost.

---

## How it works

Chrome's Prompt API (`window.LanguageModel`) is a browser JavaScript API — it cannot be
called from a server process directly. The bridge solves this with a Blazor Server circuit:

```
OpenAI client
    │ POST /v1/chat/completions
    ▼
ASP.NET Core minimal API  (localhost:5200)
    │ in-process channel
    ▼
Bridge component  (Blazor Server — browser tab must be open)
    │ JS interop
    ▼
window.LanguageModel  (Chrome's on-device AI)
```

A browser tab pointed at `/bridge` holds a persistent AI session. Incoming API requests are
queued, routed to that session, and the results are returned in OpenAI response format.
Close the tab and the API returns `503` until a new tab reconnects.

---

## Prerequisites

- Chrome 148 or later with the on-device model available
- .NET 10 SDK
- A device that supports Chrome's on-device model (not all hardware qualifies —
  the library's `GetAvailabilityAsync()` reports this at runtime)
- The `Blazor.BuiltInAI` library from this repo

---

## Running

```
dotnet run --project Blazor.BuiltInAI.Bridge.csproj
```

Then open **`http://localhost:5200/bridge`** in Chrome and wait for the status to read
**"Connected — ready to serve requests."** The tab must remain open for the API to function.

The API listens on:

| Protocol | URL |
|---|---|
| HTTP | `http://localhost:5200` |
| HTTPS | `https://localhost:7200` |

---

## Endpoints

| Method | Path | Description |
|---|---|---|
| `GET` | `/v1/models` | Lists available models |
| `POST` | `/v1/chat/completions` | Chat Completions API — streaming and non-streaming |
| `POST` | `/v1/responses` | Responses API — streaming and non-streaming, multi-turn, tool calling |
| `POST` | `/v1/session/reset` | Destroys and recreates the AI session, freeing VRAM |

---

## Testing with curl

> **Windows note:** PowerShell aliases `curl` to `Invoke-WebRequest`. Use `curl.exe` instead.

### 1. List models

Works before `/bridge` is open — no AI session required.

```
curl.exe http://localhost:5200/v1/models
```

**Expected result:** A model list with a single entry.

```json
{
  "object": "list",
  "data": [{ "id": "chrome-ai", "object": "model", "created": 1234567890, "owned_by": "local" }]
}
```

---

### 2. Disconnected bridge (503)

Run this before opening `/bridge` in Chrome.

```
curl.exe http://localhost:5200/v1/chat/completions -H "Content-Type: application/json" -d "{\"model\":\"chrome-ai\",\"messages\":[{\"role\":\"user\",\"content\":\"Hello\"}]}"
```

**Expected result:** `503 Service Unavailable` with a message explaining that the bridge tab
is not open.

---

### 3. Non-streaming completion

Open `/bridge` in Chrome first. The response waits for the full answer before returning.

```
curl.exe http://localhost:5200/v1/chat/completions -H "Content-Type: application/json" -d "{\"model\":\"chrome-ai\",\"messages\":[{\"role\":\"user\",\"content\":\"Say hello in one sentence.\"}]}"
```

**Expected result:** A complete OpenAI-format response with `finish_reason: "stop"`.

```json
{
  "id": "chatcmpl-...",
  "object": "chat.completion",
  "created": 1234567890,
  "model": "chrome-ai",
  "choices": [{
    "index": 0,
    "message": { "role": "assistant", "content": "Hello! How can I help you today?" },
    "finish_reason": "stop"
  }]
}
```

---

### 4. Streaming completion

The `-N` flag disables curl's output buffering so chunks appear as they arrive.

```
curl.exe -N http://localhost:5200/v1/chat/completions -H "Content-Type: application/json" -d "{\"model\":\"chrome-ai\",\"messages\":[{\"role\":\"user\",\"content\":\"Count to five.\"}],\"stream\":true}"
```

**Expected result:** A series of `data:` SSE events, one per token, followed by a final
chunk with `finish_reason: "stop"` and the stream terminator.

```
data: {"id":"chatcmpl-...","object":"chat.completion.chunk","created":...,"model":"chrome-ai","choices":[{"index":0,"delta":{"role":"assistant","content":"Okay"},"finish_reason":null}]}

data: {"id":"chatcmpl-...","object":"chat.completion.chunk","created":...,"model":"chrome-ai","choices":[{"index":0,"delta":{"content":"!"},"finish_reason":null}]}

... (one chunk per token) ...

data: {"id":"chatcmpl-...","object":"chat.completion.chunk","created":...,"model":"chrome-ai","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

data: [DONE]
```

---

### 5. Responses API (multi-turn)

The bridge also implements the OpenAI Responses API (`POST /v1/responses`). Clients that use
this API can send `previous_response_id` on subsequent turns for multi-turn conversations —
the bridge ignores the ID and relies on the Prompt API session's built-in history instead.

```
curl.exe -N http://localhost:5200/v1/responses -H "Content-Type: application/json" -d "{\"model\":\"chrome-ai\",\"input\":[{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"What year is it?\"}]}],\"stream\":true}"
```

The response is a series of named SSE events (`response.created`, `response.output_text.delta`,
`response.completed`, etc.) matching the OpenAI Responses API wire format.

---

### 6. Tool calling (Chat Completions)

Tool calling follows the standard OpenAI two-request protocol. The first request streams
until the model selects a tool, then closes with `finish_reason: "tool_calls"`. The client
executes the tool and sends a second `POST /v1/chat/completions` with the result as a
`role: "tool"` message. The bridge resumes the paused session and streams the final answer.

**Step 1 — send the initial request:**

```
curl.exe -N http://localhost:5200/v1/chat/completions -H "Content-Type: application/json" -d "{\"model\":\"chrome-ai\",\"messages\":[{\"role\":\"user\",\"content\":\"What is the weather in London?\"}],\"stream\":true,\"tools\":[{\"type\":\"function\",\"function\":{\"name\":\"GetWeather\",\"description\":\"Returns current weather for a city.\",\"parameters\":{\"type\":\"object\",\"properties\":{\"city\":{\"type\":\"string\"}},\"required\":[\"city\"]}}}]}"
```

**Expected result:** A `tool_calls` delta chunk followed by `finish_reason: "tool_calls"` and
`data: [DONE]`. The stream closes.

```
data: {"id":"chatcmpl-...","object":"chat.completion.chunk","created":...,"model":"chrome-ai","choices":[{"index":0,"delta":{"tool_calls":[{"id":"call_...","type":"function","function":{"name":"GetWeather","arguments":"{\"city\":\"London\"}"}}]},"finish_reason":null}]}

data: {"id":"chatcmpl-...","object":"chat.completion.chunk","created":...,"model":"chrome-ai","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

data: [DONE]
```

Copy the `call_...` ID from that chunk, execute the tool, then:

**Step 2 — send the tool result as a new request:**

```
curl.exe -N http://localhost:5200/v1/chat/completions -H "Content-Type: application/json" -d "{\"model\":\"chrome-ai\",\"messages\":[{\"role\":\"tool\",\"content\":\"Overcast, 14C, light drizzle\",\"tool_call_id\":\"call_...\"}],\"stream\":true}"
```

**Expected result:** The model's final answer streams back, then `finish_reason: "stop"` and
`data: [DONE]`.

```
data: {"id":"chatcmpl-...","object":"chat.completion.chunk","created":...,"model":"chrome-ai","choices":[{"index":0,"delta":{"role":"assistant","content":"The"},"finish_reason":null}]}

... (token by token) ...

data: {"id":"chatcmpl-...","object":"chat.completion.chunk","created":...,"model":"chrome-ai","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

data: [DONE]
```

---

## Limitations

This is a demonstration app, not a production service.

- **Browser tab required.** The `/bridge` tab must stay open in Chrome. Closing it drops all
  in-flight requests with `503` on the next call.
- **Single session.** All requests share one AI session and are serialized. There is no
  concurrency or session isolation.
- **No authentication.** Anyone with network access to port 5200 can call the API.
- **Tool calling requires streaming (Chat Completions).** On the `/v1/chat/completions`
  non-streaming path, `tools` in the request are silently ignored and the model's raw output
  is returned as plain text. Only streaming clients can use tool calling on that endpoint.
  The `/v1/responses` endpoint supports tool calling on both streaming and non-streaming paths.
- **Context window.** The model has a fixed context window (~6,000 tokens for Gemini Nano).
  When full, the session is reset and the caller receives an error.

---

## NOT PRODUCTION READY

This app is an early prototype targeting the initial stable release of the Chrome Prompt API. Useful to see what can be done with the API from Blazor, for testing and demo purposes only.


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
