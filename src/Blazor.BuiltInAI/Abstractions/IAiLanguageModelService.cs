using Blazor.BuiltInAI.Models;

namespace Blazor.BuiltInAI.Abstractions;

/// <summary>
/// Creates and checks the availability of on-device language model sessions via Chrome's Built-in AI API.
/// Register via <c>services.AddBuiltInAI()</c>. Scoped lifetime — one instance per Blazor component tree.
/// </summary>
public interface IAiLanguageModelService : IAsyncDisposable
{
    /// <summary>
    /// Checks whether the on-device language model is available for the given options.
    /// </summary>
    /// <param name="options">
    /// Optional session options used to query capability (e.g. expected input/output types).
    /// <see langword="null"/> checks general availability without capability constraints.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="AiAvailability.Available"/> if the model is ready;
    /// <see cref="AiAvailability.Downloading"/> if a download is in progress;
    /// <see cref="AiAvailability.Downloadable"/> if a download can be triggered;
    /// <see cref="AiAvailability.Unavailable"/> if the device or browser is ineligible.
    /// </returns>
    /// <remarks>
    /// Pass the same <paramref name="options"/> here that you will pass to
    /// <see cref="CreateSessionAsync"/>. Chrome evaluates eligibility against the specific
    /// configuration — querying with no options and then creating with constraints can
    /// return a misleading <see cref="AiAvailability.Available"/> result.
    /// </remarks>
    Task<AiAvailability> GetAvailabilityAsync(
        AiSessionOptions? options = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a new language model session.
    /// </summary>
    /// <param name="options">Session configuration, including any system prompt via <c>InitialPrompts</c>.</param>
    /// <param name="progress">
    /// Optional progress receiver for model download events. Fires while the model is downloading;
    /// events stop at roughly 70–90% during Chrome's silent install phase.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A new session that must be disposed after use to release VRAM.</returns>
    /// <exception cref="Exceptions.AiUnavailableException">
    /// Thrown when <c>window.LanguageModel</c> is absent or the device is ineligible.
    /// </exception>
    Task<IAiLanguageModelSession> CreateSessionAsync(
        AiSessionOptions? options = null,
        IProgress<AiDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
