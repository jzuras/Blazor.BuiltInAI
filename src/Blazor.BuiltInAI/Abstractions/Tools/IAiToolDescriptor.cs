namespace Blazor.BuiltInAI.Abstractions.Tools;

/// <summary>
/// Describes a tool that can be dispatched via <c>PromptWithToolsAsync</c>.
/// </summary>
/// <remarks>
/// Used in Phase 4 (tool dispatch via <c>responseConstraint</c> workaround).
/// Native tool use is not yet shipped in Chrome as of Chrome 148.
/// </remarks>
public interface IAiToolDescriptor
{
    /// <summary>The unique name used to identify this tool in the dispatch payload.</summary>
    string Name { get; }

    /// <summary>A human-readable description of what the tool does.</summary>
    string Description { get; }

    /// <summary>The C# type that represents the tool's parameter object.</summary>
    /// <remarks>
    /// Must be a concrete POCO type with public readable properties.
    /// Interface types and collection types are not supported and will throw
    /// <see cref="NotSupportedException"/> when the tool is dispatched.
    /// </remarks>
    Type ParameterType { get; }

    /// <summary>
    /// Invokes the tool with the deserialised parameter object and returns a string result.
    /// </summary>
    /// <param name="parameters">The deserialised parameters matching <see cref="ParameterType"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<string> InvokeAsync(object parameters, CancellationToken cancellationToken);
}
