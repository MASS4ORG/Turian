using System.Reflection;
using System.Runtime.Loader;
using Gaya.Sdk;
using Microsoft.Extensions.DependencyInjection;

namespace Gaya.Ai.Api;

/// <summary>Adds the model APIs to the Agent panel.</summary>
[Plugin("gaya.ai.api", "AI Model APIs")]
public sealed class AiApiPlugin : IPlugin
{
    // Runs before Configure needs Gaya.Ai.Api, which lies with its third-party assemblies in the subfolder. This
    // assembly names no third-party type, so the studio can scan it without them.
    static AiApiPlugin()
    {
        var assembly = typeof(AiApiPlugin).Assembly;
        var folder = Path.Combine(Path.GetDirectoryName(assembly.Location) ?? "", "api");
        if (AssemblyLoadContext.GetLoadContext(assembly) is { } context && Directory.Exists(folder))
        {
            context.Resolving += (loader, name) => Resolve(loader, folder, name);
        }
    }

    internal static Assembly? Resolve(AssemblyLoadContext context, string folder, AssemblyName name)
    {
        var path = Path.Combine(folder, $"{name.Name}.dll");
        return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
    }

    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.AddSingleton<IAgentProviderSource>(static services =>
            new ApiProviderSource(services.GetRequiredService<AiSettings>(),
                services.GetRequiredService<IEditorSettings>()));
    }
}
