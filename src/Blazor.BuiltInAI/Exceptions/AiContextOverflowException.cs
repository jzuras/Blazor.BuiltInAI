namespace Blazor.BuiltInAI.Exceptions;

/// <summary>
/// Thrown when the session's context window has been exceeded.
/// </summary>
/// <remarks>
/// The Chrome Prompt API does not surface a distinct DOMException name for context overflow.
/// This exception is raised via message-string heuristic detection.
/// </remarks>
public sealed class AiContextOverflowException : AiException
{
    /// <summary>Initialises a new instance of <see cref="AiContextOverflowException"/>.</summary>
    public AiContextOverflowException() { }

    /// <summary>Initialises a new instance of <see cref="AiContextOverflowException"/>.</summary>
    /// <param name="message">The error message.</param>
    public AiContextOverflowException(string message) : base(message) { }

    /// <summary>Initialises a new instance of <see cref="AiContextOverflowException"/>.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The inner exception.</param>
    public AiContextOverflowException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Initialises a new instance of <see cref="AiContextOverflowException"/> with a JS error name.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="jsErrorName">The JS DOMException name, if applicable.</param>
    /// <param name="inner">The inner exception, if any.</param>
    public AiContextOverflowException(string message, string? jsErrorName, Exception? inner = null)
        : base(message, jsErrorName, inner)
    {
    }
}
