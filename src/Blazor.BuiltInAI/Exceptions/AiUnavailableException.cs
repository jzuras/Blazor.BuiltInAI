namespace Blazor.BuiltInAI.Exceptions;

/// <summary>
/// Thrown when <c>window.LanguageModel</c> is absent (non-Chrome browser or Chrome &lt; 128),
/// or when the device is ineligible for the model (low VRAM, unsupported OS).
/// </summary>
public sealed class AiUnavailableException : AiException
{
    /// <summary>Initialises a new instance of <see cref="AiUnavailableException"/>.</summary>
    public AiUnavailableException() { }

    /// <summary>Initialises a new instance of <see cref="AiUnavailableException"/>.</summary>
    /// <param name="message">The error message.</param>
    public AiUnavailableException(string message) : base(message) { }

    /// <summary>Initialises a new instance of <see cref="AiUnavailableException"/>.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The inner exception.</param>
    public AiUnavailableException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Initialises a new instance of <see cref="AiUnavailableException"/> with a JS error name.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="jsErrorName">The JS DOMException name, if applicable.</param>
    /// <param name="inner">The inner exception, if any.</param>
    public AiUnavailableException(string message, string? jsErrorName, Exception? inner = null)
        : base(message, jsErrorName, inner)
    {
    }
}
