using System.Text.Json;
using Blazor.BuiltInAI.Exceptions;
using Blazor.BuiltInAI.Models;
using Microsoft.JSInterop;

namespace Blazor.BuiltInAI.Internal;

/// <summary>
/// Maps JS DOMException names and error JSON to typed C# exceptions.
/// Single change point as Chrome's error surface evolves.
/// </summary>
internal static class JsErrorMapper
{
    #region Availability parsing

    /// <summary>
    /// Parses the string returned by <c>window.LanguageModel.availability()</c> into <see cref="AiAvailability"/>.
    /// Unknown strings map to <see cref="AiAvailability.Unavailable"/> so future API additions do not throw.
    /// </summary>
    public static AiAvailability ParseAvailability(string value) =>
        value.ToUpperInvariant() switch
        {
            "AVAILABLE"    => AiAvailability.Available,
            "DOWNLOADING"  => AiAvailability.Downloading,
            "DOWNLOADABLE" => AiAvailability.Downloadable,
            _              => AiAvailability.Unavailable,
        };

    #endregion

    #region Exception mapping

    /// <summary>
    /// Maps a <see cref="JSException"/> from the Blazor interop layer to a typed library exception.
    /// </summary>
    public static AiException MapFromJSException(JSException ex)
    {
        // Module-not-found typically means window.LanguageModel is absent or the JS file failed to load.
        if (ex.Message.Contains("Failed to fetch", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("Cannot find module", StringComparison.OrdinalIgnoreCase))
        {
            return new AiUnavailableException(
                "The Built-in AI module could not be loaded. Ensure Chrome 148+ is used and the library is referenced correctly.",
                inner: ex);
        }

        // Chrome throws InvalidStateError from lm.create() when the page was open during a Chrome
        // relaunch or flag change and the model is still in a transitional state. Refreshing resolves it.
        if (ex.Message.Contains("InvalidStateError", StringComparison.OrdinalIgnoreCase))
        {
            return new AiUnavailableException(
                "Chrome's Built-in AI is in a transitional state. This can occur immediately after Chrome restarts — refresh the page and try again.",
                inner: ex);
        }

        return new AiOperationException($"A JavaScript error occurred: {ex.Message}", inner: ex);
    }

    /// <summary>
    /// Maps an error JSON object (from JS <c>beginStreaming</c> callbacks) to a typed exception.
    /// Expected shape: <c>{{ "name": "...", "message": "...", "code": 0 }}</c>.
    /// </summary>
    public static Exception MapFromJson(string errorJson)
    {
        try
        {
            var doc = JsonDocument.Parse(errorJson);
            var root = doc.RootElement;
            var name    = root.TryGetProperty("name",    out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var message = root.TryGetProperty("message", out var m) ? m.GetString() ?? string.Empty : string.Empty;

            return name switch
            {
                "AbortError"         => new OperationCanceledException(message),
                "QuotaExceededError" => new AiQuotaExceededException(message, jsErrorName: name),
                "NotSupportedError"  => new AiUnavailableException(message, jsErrorName: name),
                // Context overflow is signalled as InvalidStateError with a specific message.
                // Must be checked before the plain InvalidStateError arm.
                _ when IsContextOverflow(message) => new AiContextOverflowException(message, jsErrorName: name),
                "InvalidStateError"  => new AiUnavailableException(message, jsErrorName: name),
                _                    => new AiOperationException(message, jsErrorName: name),
            };
        }
        catch (JsonException)
        {
            return new AiOperationException($"An unrecognised error occurred. Raw payload: {errorJson}");
        }
    }

    #endregion

    #region Helpers

    private static bool IsContextOverflow(string message) =>
        message.Contains("context", StringComparison.OrdinalIgnoreCase) &&
        message.Contains("overflow", StringComparison.OrdinalIgnoreCase);

    #endregion
}
