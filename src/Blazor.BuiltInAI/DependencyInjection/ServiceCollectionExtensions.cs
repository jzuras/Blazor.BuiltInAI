using Blazor.BuiltInAI.Abstractions;
using Blazor.BuiltInAI.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Blazor.BuiltInAI.DependencyInjection;

/// <summary>Extension methods for registering Built-in AI services with the DI container.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Built-in AI services with Scoped lifetime.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same <see cref="IServiceCollection"/> for chaining.</returns>
    public static IServiceCollection AddBuiltInAI(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IAiLanguageModelService, AiLanguageModelService>();
        return services;
    }
}
