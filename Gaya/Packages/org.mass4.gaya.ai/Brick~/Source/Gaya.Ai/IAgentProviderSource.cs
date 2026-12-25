namespace Gaya.Ai;

/// <summary>
/// Adds agents to the chat from another plugin, such as the model APIs. Every one registered in the service
/// collection is asked.
/// </summary>
public interface IAgentProviderSource
{
    /// <summary>The agents offered now.</summary>
    IReadOnlyList<IAgentProvider> Providers { get; }

    /// <summary>Raised after <see cref="Providers"/> changed, such as when the user edited their settings.</summary>
    event Action? Changed;
}
