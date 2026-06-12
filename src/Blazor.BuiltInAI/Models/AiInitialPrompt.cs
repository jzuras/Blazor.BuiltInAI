namespace Blazor.BuiltInAI.Models;

/// <summary>
/// A message in the session's initial prompt history.
/// </summary>
/// <remarks>
/// This is the only correct way to set a system prompt for Chrome's Built-in AI.
/// The <c>systemPrompt</c> field seen in older documentation is silently ignored by Chrome.
/// Always use <c>initialPrompts</c> with <c>role: "system"</c>.
/// </remarks>
public sealed class AiInitialPrompt
{
    /// <summary>
    /// The role of the message sender: <c>"system"</c>, <c>"user"</c>, or <c>"assistant"</c>.
    /// </summary>
    /// <remarks>
    /// Prefer the factory methods <see cref="System(string)"/>, <see cref="User(string)"/>,
    /// and <see cref="Assistant(string)"/> over setting this property directly.
    /// An invalid role value will cause <see cref="ArgumentException"/> to be thrown from
    /// <see cref="Blazor.BuiltInAI.Abstractions.IAiLanguageModelService.CreateSessionAsync"/>.
    /// </remarks>
    public required string Role { get; init; }

    /// <summary>The message content.</summary>
    public required string Content { get; init; }

    /// <summary>Creates a system-role prompt with the given content.</summary>
    /// <param name="content">The system instruction text.</param>
    public static AiInitialPrompt System(string content) =>
        new() { Role = "system", Content = content };

    /// <summary>Creates a user-role prompt with the given content.</summary>
    /// <param name="content">The user message text.</param>
    public static AiInitialPrompt User(string content) =>
        new() { Role = "user", Content = content };

    /// <summary>Creates an assistant-role prompt with the given content.</summary>
    /// <param name="content">The assistant message text.</param>
    public static AiInitialPrompt Assistant(string content) =>
        new() { Role = "assistant", Content = content };
}
