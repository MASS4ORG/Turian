using System.Text.Json.Nodes;

namespace Gaya.Sdk;

/// <summary>A ready-made debug configuration the user can start from.</summary>
/// <param name="Name">What the template is called.</param>
/// <param name="Request">Either <c>launch</c> or <c>attach</c>.</param>
/// <param name="Configuration">The configuration's properties, which may hold variables such as <c>${workspaceFolder}</c>.</param>
public sealed record DebugConfigurationTemplate(string Name, string Request, JsonObject Configuration);

/// <summary>What a debug adapter definition may use to decide how to start the adapter and fill its configurations.</summary>
/// <param name="Workspace">The open folder.</param>
/// <param name="Logger">Where the definition reports why an adapter is unavailable.</param>
public sealed record DebugAdapterContext(IWorkspaceContext Workspace, ILogger Logger);

/// <summary>
/// A debug adapter a brick offers: how to start it and which configurations it knows. An editor brick that talks the
/// protocol finds it through <see cref="IDebugAdapterCatalog"/>.
/// </summary>
public abstract class DebugAdapterDefinition
{
    /// <summary>The adapter's protocol type, such as <c>coreclr</c>; registering it again replaces the earlier definition.</summary>
    public abstract string Id { get; }

    /// <summary>What the adapter is called in menus and messages.</summary>
    public abstract string DisplayName { get; }

    /// <summary>The language ids the adapter debugs, such as <c>csharp</c>.</summary>
    public abstract IReadOnlyList<string> LanguageIds { get; }

    /// <summary>Finds or acquires the adapter and says how to start it.</summary>
    /// <param name="context">The open folder and a logger.</param>
    /// <param name="cancellation">Cancels the lookup, such as a download.</param>
    /// <returns>The launch, or null when the adapter is unavailable, after saying why through the context's logger.</returns>
    public abstract Task<ProcessLaunch?> ResolveAsync(DebugAdapterContext context, CancellationToken cancellation);

    /// <summary>The configurations the user can start from.</summary>
    public virtual IReadOnlyList<DebugConfigurationTemplate> Templates => [];

    /// <summary>Fills the variables of a configuration before it is sent to the adapter.</summary>
    /// <param name="configuration">The configuration as the user wrote it.</param>
    /// <param name="context">The open folder and a logger.</param>
    /// <returns>The configuration to send.</returns>
    public virtual JsonObject ResolveConfiguration(JsonObject configuration, DebugAdapterContext context) =>
        configuration;
}

/// <summary>The debug adapter definitions bricks contributed, which the bricks that run them read.</summary>
public interface IDebugAdapterCatalog
{
    /// <summary>Every registered definition, in registration order.</summary>
    IReadOnlyList<DebugAdapterDefinition> All { get; }

    /// <summary>Adds a definition; one with the same id is replaced.</summary>
    /// <param name="definition">The definition to add.</param>
    /// <returns>The registration; disposing it removes the definition unless a later registration replaced it.</returns>
    IDisposable Register(DebugAdapterDefinition definition);

    /// <summary>The definition with a protocol type.</summary>
    /// <param name="type">The type, such as <c>coreclr</c>; the case is ignored.</param>
    /// <returns>The definition, or null when none has it.</returns>
    DebugAdapterDefinition? ForType(string type);

    /// <summary>The first registered definition that debugs a language.</summary>
    /// <param name="languageId">The language id, such as <c>csharp</c>; the case is ignored.</param>
    /// <returns>The definition, or null when none debugs it.</returns>
    DebugAdapterDefinition? ForLanguage(string languageId);

    /// <summary>Raised after a definition was added, replaced or removed.</summary>
    event Action? Changed;
}
