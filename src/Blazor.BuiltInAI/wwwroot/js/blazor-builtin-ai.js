// blazor-builtin-ai.js — Chrome Built-in AI interop module
//
// All Chrome Prompt API calls are isolated here. If Chrome changes the API,
// only this file and JsErrorMapper.cs need to change.
//
// IMPORTANT: window.LanguageModel is the correct global (Chrome 128+).
// The old window.ai.languageModel no longer exists.

// Stores one AbortController per live session so C# can cancel a streaming call.
const _abortControllers = new WeakMap();

// .NET method names invoked via DotNetObjectReference — constants prevent silent typo failures.
const ON_DOWNLOAD_PROGRESS = 'OnDownloadProgress';
const ON_CHUNK = 'OnChunk';
const ON_COMPLETE = 'OnComplete';
const ON_ERROR = 'OnError';

// Ensures expectedOutputs contains at least one entry with a languages array.
// Chrome logs a warning when languages is absent; 'en' is the safe default.
function ensureOutputLanguage(options) {
    if (!options.expectedOutputs || options.expectedOutputs.length === 0) {
        options.expectedOutputs = [{ type: 'text', languages: ['en'] }];
    } else {
        for (const entry of options.expectedOutputs) {
            entry.languages = entry.languages ?? ['en'];
        }
    }
}

// ---------------------------------------------------------------------------
// Availability
// ---------------------------------------------------------------------------

/**
 * Checks whether the on-device language model is available.
 * Chrome 148 returns: "available" | "downloading" | "downloadable" | "unavailable".
 * The W3C spec uses "readily" | "after-download" instead of "available" | "downloadable".
 * See JS-API-COMPAT.md — Spec Drift section — before changing ParseAvailability() to match.
 * @param {string} optionsJson - Serialised AiSessionOptions (C# JSON) or empty string.
 */
export async function checkAvailability(optionsJson) {
    if (typeof window.LanguageModel === 'undefined') {
        return 'unavailable';
    }
    const options = optionsJson ? JSON.parse(optionsJson) : {};
    ensureOutputLanguage(options);
    return await window.LanguageModel.availability(options);
}

// ---------------------------------------------------------------------------
// Session creation
// ---------------------------------------------------------------------------

/**
 * Creates a new language model session.
 * Returns the live JS session object; Blazor wraps it as IJSObjectReference automatically.
 * @param {string} optionsJson - Serialised AiSessionOptions or empty string.
 * @param {any} progressCallbackRef - DotNetObjectReference for download progress (Phase 3); null for Phase 1.
 */
export async function createSession(optionsJson, progressCallbackRef) {
    const options = optionsJson ? JSON.parse(optionsJson) : {};
    ensureOutputLanguage(options);

    if (progressCallbackRef) {
        options.monitor = (monitor) => {
            monitor.addEventListener('downloadprogress', async (e) => {
                try {
                    await progressCallbackRef.invokeMethodAsync(ON_DOWNLOAD_PROGRESS, e.loaded, e.total);
                } catch { /* circuit disconnected */ }
            });
        };
    }

    return await window.LanguageModel.create(options);
}

// ---------------------------------------------------------------------------
// Prompting
// ---------------------------------------------------------------------------

/**
 * Sends a prompt and waits for the complete response.
 * @param {any} sessionRef - IJSObjectReference to the live session.
 * @param {string} text - The prompt text.
 */
export async function prompt(sessionRef, text) {
    return await sessionRef.prompt(text);
}

// ---------------------------------------------------------------------------
// Session lifecycle
// ---------------------------------------------------------------------------

/**
 * Destroys the session and releases VRAM.
 * @param {any} sessionRef - IJSObjectReference to the live session.
 */
export async function destroySession(sessionRef) {
    await sessionRef.destroy?.();
}

/**
 * Returns the number of tokens consumed in the current session context.
 * @param {any} sessionRef - IJSObjectReference to the live session.
 */
export function getContextUsage(sessionRef) {
    return sessionRef.contextUsage ?? 0;
}

/**
 * Returns the total token capacity of the session's context window.
 * @param {any} sessionRef - IJSObjectReference to the live session.
 */
export function getContextWindow(sessionRef) {
    return sessionRef.contextWindow ?? 0;
}

// ---------------------------------------------------------------------------
// Streaming
// ---------------------------------------------------------------------------

/**
 * Starts a streaming prompt and drives the response back into C# via callbackRef.
 * Each iteration yields a delta (new text only); chunks are forwarded as-is.
 * @param {any} sessionRef     - IJSObjectReference to the live session.
 * @param {string} text        - The prompt text.
 * @param {any} callbackRef    - DotNetObjectReference<StreamingCallbackBridge>.
 */
export async function beginStreaming(sessionRef, text, callbackRef) {
    const controller = _abortControllers.get(sessionRef);
    const options = controller ? { signal: controller.signal } : {};

    try {
        const stream = sessionRef.promptStreaming(text, options);

        for await (const chunk of stream) {
            if (chunk) {
                await callbackRef.invokeMethodAsync(ON_CHUNK, chunk);
            }
        }

        await callbackRef.invokeMethodAsync(ON_COMPLETE);
    } catch (e) {
        const errorJson = JSON.stringify({
            name:    e?.name    ?? 'Error',
            message: e?.message ?? String(e),
            code:    e?.code    ?? 0,
        });
        await callbackRef.invokeMethodAsync(ON_ERROR, errorJson);
    } finally {
        _abortControllers.delete(sessionRef);
    }
}

// ---------------------------------------------------------------------------
// Constrained prompting (tool dispatch / structured output)
// ---------------------------------------------------------------------------

/**
 * Sends a prompt with a JSON Schema constraint applied via responseConstraint.
 * @param {any} sessionRef  - IJSObjectReference to the live session.
 * @param {string} text     - The prompt text.
 * @param {string} schemaJson - Serialised JSON Schema for responseConstraint.
 */
export async function promptConstrained(sessionRef, text, schemaJson) {
    let schema;
    try {
        schema = JSON.parse(schemaJson);
    } catch (e) {
        throw new Error(`promptConstrained: invalid schemaJson — ${e.message}`);
    }
    return await sessionRef.prompt(text, { responseConstraint: schema });
}

// ---------------------------------------------------------------------------
// Session cloning and history injection (kludge — used by tool routing)
// ---------------------------------------------------------------------------

/**
 * Creates an independent copy of the session with the same initial configuration.
 * Used by the tool-routing kludge so routing turns do not pollute the main session.
 * @param {any} sessionRef - IJSObjectReference to the live session.
 */
export async function cloneSession(sessionRef) {
    return await sessionRef.clone();
}

/**
 * Appends completed conversation turns to the session history without generating
 * a model response. Only "user" and "assistant" roles are accepted by the underlying API.
 * @param {any} sessionRef   - IJSObjectReference to the live session.
 * @param {string} turnsJson - JSON array of {role, content} objects.
 */
export async function appendToSession(sessionRef, turnsJson) {
    try {
        const turns = JSON.parse(turnsJson);
        await sessionRef.append(turns);
    } catch (e) {
        throw new Error(`appendToSession failed: ${e?.message ?? String(e)}`);
    }
}

// ---------------------------------------------------------------------------
// Cancellation
// ---------------------------------------------------------------------------

/**
 * Creates an AbortController for the session and stores it for use by beginStreaming.
 * Must be called before beginStreaming so the signal is available.
 * @param {any} sessionRef - IJSObjectReference to the live session.
 */
export function createAbortController(sessionRef) {
    _abortControllers.set(sessionRef, new AbortController());
}

/**
 * Aborts the active streaming operation for the session, if any, then removes the controller.
 * @param {any} sessionRef - IJSObjectReference to the live session.
 */
export function abortController(sessionRef) {
    const controller = _abortControllers.get(sessionRef);
    if (controller) {
        controller.abort();
        _abortControllers.delete(sessionRef);
    }
}
