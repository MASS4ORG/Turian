namespace Gaya.Sdk;

/// <summary>
/// Optional companion of <see cref="DebugAdapterDefinition"/> for an adapter that knows which configurations the open
/// workspace needs, such as one launch per application project, instead of only the fixed
/// <see cref="DebugAdapterDefinition.Templates"/>.
/// </summary>
public interface IDebugConfigurationSource
{
    /// <summary>The configurations the open workspace can be debugged with.</summary>
    /// <param name="context">The open folder and a logger.</param>
    /// <param name="cancellation">Cancels the lookup.</param>
    /// <returns>
    /// Ready configurations whose properties may include <c>preLaunchTask</c>, the id of an <see cref="ITaskCatalog"/>
    /// task to finish before the adapter starts; empty when the workspace has nothing to debug.
    /// </returns>
    Task<IReadOnlyList<DebugConfigurationTemplate>> GetConfigurationsAsync(
        DebugAdapterContext context, CancellationToken cancellation);
}
