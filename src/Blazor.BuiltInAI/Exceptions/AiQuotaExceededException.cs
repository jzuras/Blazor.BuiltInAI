namespace Blazor.BuiltInAI.Exceptions;

/// <summary>
/// Thrown when a rate or quota limit has been hit for the on-device model.
/// </summary>
/// <remarks>
/// Maps from the JS <c>QuotaExceededError</c> DOMException name returned by the Chrome
/// Prompt API. The <see cref="AiException.JsErrorName"/> property will contain
/// <c>"QuotaExceededError"</c> when this exception originates from JavaScript.
/// </remarks>
public sealed class AiQuotaExceededException : AiException
{
    /// <summary>Initialises a new instance of <see cref="AiQuotaExceededException"/>.</summary>
    public AiQuotaExceededException() { }

    /// <summary>Initialises a new instance of <see cref="AiQuotaExceededException"/>.</summary>
    /// <param name="message">The error message.</param>
    public AiQuotaExceededException(string message) : base(message) { }

    /// <summary>Initialises a new instance of <see cref="AiQuotaExceededException"/>.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The inner exception.</param>
    public AiQuotaExceededException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Initialises a new instance of <see cref="AiQuotaExceededException"/> with a JS error name.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="jsErrorName">The JS DOMException name, if applicable.</param>
    /// <param name="inner">The inner exception, if any.</param>
    public AiQuotaExceededException(string message, string? jsErrorName, Exception? inner = null)
        : base(message, jsErrorName, inner)
    {
    }
}
