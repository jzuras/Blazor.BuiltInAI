namespace Blazor.BuiltInAI.Models;

/// <summary>
/// Describes the availability state of the on-device language model.
/// Maps 1:1 to the strings returned by <c>window.LanguageModel.availability()</c>.
/// </summary>
public enum AiAvailability
{
    /// <summary>Model is ready; <c>create()</c> resolves immediately.</summary>
    Available,

    /// <summary>Model is currently downloading; <c>create()</c> will wait and fire progress events.</summary>
    Downloading,

    /// <summary>Model has not started downloading; <c>create()</c> will trigger a download.</summary>
    Downloadable,

    /// <summary>Device is not eligible (low VRAM, unsupported OS, non-Chrome browser, etc.).</summary>
    Unavailable,
}
