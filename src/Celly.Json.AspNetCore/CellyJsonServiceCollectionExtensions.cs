using Celly.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Dependency injection registration helpers for <c>Celly.Json.AspNetCore</c>.
/// </summary>
public static class CellyJsonServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="CelEnv"/>, <see cref="CelJsonOptions"/>, <see cref="ICelProgramCache"/>,
    /// <see cref="CellyJsonAspNetCoreOptions"/>, and <see cref="CelAuthorizationHandler"/> in the DI container.
    /// </summary>
    public static IServiceCollection AddCellyJson(
        this IServiceCollection services,
        Action<CellyJsonAspNetCoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new CellyJsonAspNetCoreOptions();
        configure?.Invoke(options);

        var libraries = new List<CelLibrary>();
        if (options.EnableJsonLibrary)
        {
            libraries.Add(JsonLibrary.Create(options.JsonOptions));
        }

        if (options.EnableOptionalSyntax)
        {
            libraries.Add(OptionalsLibrary.Instance);
        }

        foreach (CelLibrary lib in options.AdditionalLibraries)
        {
            libraries.Add(lib);
        }

        CelEnvSettings envSettings = options.EvalLimits is not null
            ? new CelEnvSettings
            {
                Adapter = new JsonTypeAdapter(options.JsonOptions),
                EnableOptionalSyntax = options.EnableOptionalSyntax,
                Libraries = libraries,
                EvalLimits = options.EvalLimits,
            }
            : new CelEnvSettings
            {
                Adapter = new JsonTypeAdapter(options.JsonOptions),
                EnableOptionalSyntax = options.EnableOptionalSyntax,
                Libraries = libraries,
            };

        CelEnv env = CelEnv.Create(envSettings);

        services.TryAddSingleton(options);
        services.TryAddSingleton(options.JsonOptions);
        services.TryAddSingleton(env);
        services.TryAddSingleton<ICelProgramCache>(sp => new CelProgramCache(sp.GetRequiredService<CelEnv>(), options.MaxCachedPrograms));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthorizationHandler, CelAuthorizationHandler>());

        return services;
    }
}
