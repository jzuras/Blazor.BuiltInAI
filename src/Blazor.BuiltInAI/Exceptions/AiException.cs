namespace Blazor.BuiltInAI.Exceptions;

/// <summary>
/// Base class for all exceptions thrown by the Blazor.BuiltInAI library.
/// </summary>
public class AiException : Exception
{
    /// <summary>
    /// The <c>DOMException.name</c> from JavaScript, preserved for diagnostics.
    /// <see langword="null"/> when the error did not originate from a JS DOMException.
    /// </summary>
    public string? JsErrorName { get; }

    /// <summary>Initialises a new instance of <see cref="AiException"/>.</summary>
    public AiException() { }

    /// <summary>Initialises a new instance of <see cref="AiException"/>.</summary>
    /// <param name="message">The error message.</param>
    public AiException(string message) : base(message) { }

    /// <summary>Initialises a new instance of <see cref="AiException"/>.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The inner exception.</param>
    public AiException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Initialises a new instance of <see cref="AiException"/> with a JS error name.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="jsErrorName">The JS DOMException name, if applicable.</param>
    /// <param name="inner">The inner exception, if any.</param>
    public AiException(string message, string? jsErrorName, Exception? inner = null)
        : base(message, inner)
    {
        this.JsErrorName = jsErrorName;
    }
}
