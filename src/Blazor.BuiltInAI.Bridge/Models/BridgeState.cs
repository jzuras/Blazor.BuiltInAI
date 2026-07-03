namespace Blazor.BuiltInAI.Bridge.Models;

/// <summary>Indicates whether the browser bridge is available to process requests.</summary>
internal enum BridgeState
{
    /// <summary>No browser tab has the Bridge component connected.</summary>
    Disconnected,

    /// <summary>A browser tab is connected and the AI session is ready.</summary>
    Ready,

    /// <summary>A request is currently being processed by the bridge.</summary>
    Busy,
}
