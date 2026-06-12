using Microsoft.JSInterop;
using Blazor.BuiltInAI.Models;

namespace Blazor.BuiltInAI.Internal;

/// <summary>
/// Receives download progress callbacks from the JS <c>downloadprogress</c> event and forwards
/// them as <see cref="AiDownloadProgress"/> instances to an <see cref="IProgress{T}"/> caller.
/// </summary>
/// <remarks>
/// Passed to JS as a <c>DotNetObjectReference</c>. JS calls <see cref="OnDownloadProgress"/>
/// for each event. Chrome delivers <c>e.loaded</c> as a 0.0–1.0 fraction and <c>e.total</c>
/// as <c>1.0</c>; both are scaled to 0–100 integers before reporting.
/// </remarks>
internal sealed class DownloadProgressBridge : IDisposable
{
    private IProgress<AiDownloadProgress> Progress { get; }
    private bool Disposed { get; set; }

    internal DownloadProgressBridge(IProgress<AiDownloadProgress> progress)
    {
        this.Progress = progress;
    }

    #region JSInvokable callbacks

    /// <summary>Called by JS for each <c>downloadprogress</c> event on the AI session.</summary>
    [JSInvokable]
    public void OnDownloadProgress(double loaded, double total)
    {
        if (this.Disposed)
        {
            return;
        }

        this.Progress.Report(new AiDownloadProgress
        {
            Loaded = (long)(loaded * 100),
            Total = 100,
        });
    }

    #endregion

    #region Disposal

    /// <inheritdoc />
    public void Dispose()
    {
        this.Disposed = true;
    }

    #endregion
}
