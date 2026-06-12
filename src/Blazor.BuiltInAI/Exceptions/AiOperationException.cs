namespace Blazor.BuiltInAI.Exceptions;

/// <summary>
/// Thrown when a prompt or session operation fails with a JS DOMException that is not
/// otherwise mapped to a more specific exception type.
/// </summary>
public sealed class AiOperationException : AiException
{
    /// <summary>Initialises a new instance of <see cref="AiOperationException"/>.</summary>
    public AiOperationException() { }

    /// <summary>Initialises a new instance of <see cref="AiOperationException"/>.</summary>
    /// <param name="message">The error message.</param>
    public AiOperationException(string message) : base(message) { }

    /// <summary>Initialises a new instance of <see cref="AiOperationException"/>.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="inner">The inner exception.</param>
    public AiOperationException(string message, Exception inner) : base(message, inner) { }

    /// <summary>Initialises a new instance of <see cref="AiOperationException"/> with a JS error name.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="jsErrorName">The JS DOMException name, if applicable.</param>
    /// <param name="inner">The inner exception, if any.</param>
    public AiOperationException(string message, string? jsErrorName, Exception? inner = null)
        : base(message, jsErrorName, inner)
    {
    }
}
