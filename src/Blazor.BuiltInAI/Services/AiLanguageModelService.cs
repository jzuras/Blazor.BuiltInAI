using System.Text.Json;
using System.Text.Json.Serialization;
using Blazor.BuiltInAI.Abstractions;
using Blazor.BuiltInAI.Exceptions;
using Blazor.BuiltInAI.Internal;
using Blazor.BuiltInAI.Models;
using Microsoft.JSInterop;

namespace Blazor.BuiltInAI.Services;

/// <summary>
/// Default implementation of <see cref="IAiLanguageModelService"/>.
/// Lazy-loads the <c>blazor-builtin-ai.js</c> ES module on first use.
/// </summary>
public sealed class AiLanguageModelService : IAiLanguageModelService
{
    private static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static HashSet<string> ValidRoles { get; } =
        new(StringComparer.OrdinalIgnoreCase) { "system", "user", "assistant" };

    private IJSRuntime Js { get; }
    private SemaphoreSlim ModuleLock { get; } = new(1, 1);
    private IJSObjectReference? Module { get; set; }

#pragma warning disable JCZ001 // Interlocked.Exchange requires a ref to a field, not a property
    private int _disposed; // 0 = live, 1 = disposed; use Interlocked, never read directly
#pragma warning restore JCZ001

    /// <summary>Initialises a new instance of <see cref="AiLanguageModelService"/>.</summary>
    /// <param name="js">The Blazor JS runtime, injected by DI.</param>
    public AiLanguageModelService(IJSRuntime js)
    {
        this.Js = js;
    }

    #region IAiLanguageModelService

    /// <inheritdoc />
    public async Task<AiAvailability> GetAvailabilityAsync(
        AiSessionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var module = await this.GetModuleAsync(cancellationToken);
        var optionsJson = options is not null
            ? JsonSerializer.Serialize(options, JsonOptions)
            : string.Empty;

        try
        {
            var result = await module.InvokeAsync<string>(
                "checkAvailability", cancellationToken, new object?[] { optionsJson });
            return JsErrorMapper.ParseAvailability(result);
        }
        catch (JSException ex)
        {
            throw JsErrorMapper.MapFromJSException(ex);
        }
    }

    /// <inheritdoc />
    public async Task<IAiLanguageModelSession> CreateSessionAsync(
        AiSessionOptions? options = null,
        IProgress<AiDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var module = await this.GetModuleAsync(cancellationToken);

        // When tools are declared, augment InitialPrompts with the auto-generated routing system
        // prompt. Tools themselves are [JsonIgnore] and never sent to JS.
        IReadOnlyList<AiLanguageModelTool> tools = [];
        AiSessionOptions? jsOptions = options;
        if (options?.Tools is { Count: > 0 } toolList)
        {
            tools = toolList.ToList();
            var routingPrompt = ToolRoutingPromptBuilder.Build(tools);

            // Chrome requires exactly one system message and it must be first.
            // Merge the routing prompt with any existing system prompt rather than
            // appending a second system message, which throws at session creation.
            var existingSystem = options.InitialPrompts.FirstOrDefault(p => p.Role == "system");
            var otherPrompts   = options.InitialPrompts.Where(p => p.Role != "system").ToList();
            var mergedSystem   = existingSystem is not null
                ? existingSystem.Content + "\n\n" + routingPrompt
                : routingPrompt;

            jsOptions = new AiSessionOptions
            {
                InitialPrompts  = [AiInitialPrompt.System(mergedSystem), ..otherPrompts],
                ExpectedInputs  = options.ExpectedInputs,
                ExpectedOutputs = options.ExpectedOutputs,
            };
        }

        // Validate InitialPrompts roles before sending to JS.
        ValidateInitialPrompts(jsOptions?.InitialPrompts ?? options?.InitialPrompts);

        var optionsJson = jsOptions is not null
            ? JsonSerializer.Serialize(jsOptions, JsonOptions)
            : string.Empty;

        try
        {
            IJSObjectReference sessionRef;

            if (progress is not null)
            {
                using var bridge = new DownloadProgressBridge(progress);
                using var bridgeRef = DotNetObjectReference.Create(bridge);
                sessionRef = await module.InvokeAsync<IJSObjectReference>(
                    "createSession", cancellationToken, new object?[] { optionsJson, bridgeRef });
            }
            else
            {
                sessionRef = await module.InvokeAsync<IJSObjectReference>(
                    "createSession", cancellationToken, new object?[] { optionsJson, null });
            }

            var session = new AiLanguageModelSession(module, sessionRef, tools);
            try
            {
                await session.InitializeAsync(cancellationToken);
                return session;
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }
        }
        catch (JSException ex)
        {
            var mapped = JsErrorMapper.MapFromJSException(ex);
            if (mapped is AiUnavailableException)
            {
                throw mapped;
            }

            throw new AiOperationException($"Failed to create a language model session: {ex.Message}", inner: ex);
        }
    }

    #endregion

    #region Module loading

    private async Task<IJSObjectReference> GetModuleAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(this._disposed != 0, this);

        // Fast path — no lock needed once the module is loaded.
        var cached = this.Module;
        if (cached is not null)
        {
            return cached;
        }

        await this.ModuleLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(this._disposed != 0, this);

            // Re-check under the lock; another caller may have loaded it while we waited.
            if (this.Module is not null)
            {
                return this.Module;
            }

            this.Module = await this.Js.InvokeAsync<IJSObjectReference>(
                "import",
                cancellationToken,
                "./_content/Blazor.BuiltInAI/js/blazor-builtin-ai.js");
            return this.Module;
        }
        catch (JSException ex)
        {
            throw new AiUnavailableException(
                "Failed to load the Built-in AI interop module. Ensure Chrome 148+ is in use and the library NuGet package is correctly referenced.",
                inner: ex);
        }
        finally
        {
            this.ModuleLock.Release();
        }
    }

    #endregion

    #region IAsyncDisposable

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref this._disposed, 1) != 0)
        {
            return;
        }

        if (this.Module is not null)
        {
            try
            {
                await this.Module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // Browser navigated away; module reference is already invalid.
            }
        }

        this.ModuleLock.Dispose();
    }

    #endregion

    #region Validation

    private static void ValidateInitialPrompts(IList<AiInitialPrompt>? prompts)
    {
        if (prompts is null)
        {
            return;
        }

        var invalid = prompts.FirstOrDefault(p => !ValidRoles.Contains(p.Role));
        if (invalid is not null)
        {
            throw new ArgumentException(
                $"Invalid role '{invalid.Role}' in InitialPrompts. " +
                $"Valid values: \"system\", \"user\", \"assistant\".");
        }
    }

    #endregion
}
