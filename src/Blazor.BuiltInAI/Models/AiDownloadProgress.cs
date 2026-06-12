namespace Blazor.BuiltInAI.Models;

/// <summary>
/// Progress information for a model download reported by Chrome's <c>downloadprogress</c> event.
/// </summary>
/// <remarks>
/// Chrome delivers <c>e.loaded</c> as a 0.0–1.0 fraction and <c>e.total</c> as <c>1.0</c>
/// (by spec design, not bytes). Progress events stop firing at roughly 70–90% while Chrome
/// runs a silent decompression and verification phase. Use <see cref="Percentage"/> for display.
/// </remarks>
public sealed class AiDownloadProgress
{
    /// <summary>
    /// The loaded amount, scaled to 0–100.
    /// </summary>
    public long Loaded { get; init; }

    /// <summary>
    /// The total amount. Always <c>100</c> after scaling.
    /// </summary>
    public long Total { get; init; }

    /// <summary>
    /// The download percentage (0–100). Returns <c>0</c> if <see cref="Total"/> is zero.
    /// </summary>
    public double Percentage => this.Total > 0 ? (double)this.Loaded / this.Total * 100 : 0;
}
