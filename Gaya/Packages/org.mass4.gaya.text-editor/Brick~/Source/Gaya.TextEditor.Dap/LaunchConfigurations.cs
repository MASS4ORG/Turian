namespace Gaya.TextEditor.Dap;

/// <summary>The launch configurations the user can pick: those kept with the workspace, or, while it keeps none, what the
/// debug adapters suggest for it. The suggestions are looked up in the background and cached.</summary>
public sealed class LaunchConfigurations : IDisposable
{
    readonly DebugSettings settings;
    readonly IEditorSettings? editor;
    readonly IDebugAdapterCatalog catalog;
    readonly IWorkspaceContext workspace;
    readonly ILogger logger;
    readonly Lock gate = new();
    CancellationTokenSource? lookup;
    volatile IReadOnlyList<LaunchConfiguration> suggested = [];

    /// <summary>Follows the adapters and the open folder.</summary>
    /// <param name="settings">What the workspace keeps.</param>
    /// <param name="editor">Persists changes to <paramref name="settings"/>; null keeps them in memory.</param>
    /// <param name="catalog">The adapters whose suggestions are offered.</param>
    /// <param name="workspace">The open folder, which the suggestions are for.</param>
    /// <param name="logger">Where a failed lookup is reported.</param>
    public LaunchConfigurations(DebugSettings settings, IEditorSettings? editor, IDebugAdapterCatalog catalog,
        IWorkspaceContext workspace, ILogger logger)
    {
        this.settings = settings;
        this.editor = editor;
        this.catalog = catalog;
        this.workspace = workspace;
        this.logger = logger;
        catalog.Changed += Refresh;
        workspace.Changed += Refresh;
    }

    /// <summary>Raised, from any thread, when the available configurations or the selected one changed.</summary>
    public event Action? Changed;

    /// <summary>The configurations kept with the workspace.</summary>
    public IReadOnlyList<LaunchConfiguration> Saved => settings.Configurations;

    /// <summary>What the adapters suggest for the open folder, as of the last lookup.</summary>
    public IReadOnlyList<LaunchConfiguration> Suggested => suggested;

    /// <summary>The configurations to pick from: the saved ones, or the suggestions while none is saved.</summary>
    public IReadOnlyList<LaunchConfiguration> Available =>
        settings.Configurations.Count > 0 ? settings.Configurations : suggested;

    /// <summary>Whether <paramref name="configuration"/> is kept with the workspace rather than only suggested.</summary>
    public bool IsSaved(LaunchConfiguration configuration) => settings.Configurations.Contains(configuration);

    /// <summary>The configuration that starts debugging: the one the user picked, else the first available; null when there is none.</summary>
    public LaunchConfiguration? Selected
    {
        get
        {
            var available = Available;
            return available.FirstOrDefault(configuration => configuration.Name == settings.Selected)
                ?? available.FirstOrDefault();
        }
    }

    /// <summary>Makes a configuration the one that starts debugging.</summary>
    public void Select(LaunchConfiguration configuration)
    {
        if (settings.Selected == configuration.Name)
        {
            return;
        }

        settings.Selected = configuration.Name;
        Persist();
    }

    /// <summary>Keeps a suggestion with the workspace so it can be edited; nothing is done to one that is saved already.</summary>
    /// <returns>The saved configuration, which is a copy of a suggestion.</returns>
    public LaunchConfiguration Keep(LaunchConfiguration configuration)
    {
        if (IsSaved(configuration))
        {
            return configuration;
        }

        var kept = configuration.Clone();
        settings.Configurations = [.. settings.Configurations, kept];
        settings.Selected = kept.Name;
        Persist();
        return kept;
    }

    /// <summary>Adds an empty launch configuration for an adapter and selects it.</summary>
    /// <param name="type">The adapter's protocol type.</param>
    public LaunchConfiguration Add(string type)
    {
        var name = Unique("New configuration");
        var added = new LaunchConfiguration { Name = name, Type = type };
        settings.Configurations = [.. settings.Configurations, added];
        settings.Selected = name;
        Persist();
        return added;
    }

    /// <summary>Stops keeping a configuration.</summary>
    public void Remove(LaunchConfiguration configuration)
    {
        if (settings.Configurations.Remove(configuration))
        {
            Persist();
        }
    }

    /// <summary>Tells that a kept configuration was edited, so the workspace saves it.</summary>
    public void Edited(LaunchConfiguration configuration)
    {
        if (IsSaved(configuration))
        {
            if (settings.Selected.Length == 0 || Selected == configuration)
            {
                settings.Selected = configuration.Name;
            }

            Persist();
        }
    }

    /// <summary>Looks the suggestions up again, ending a lookup that still runs.</summary>
    public void Refresh() => _ = RefreshAsync();

    /// <summary>Looks the suggestions up: each adapter's own for the folder, then its fixed templates.</summary>
    public async Task RefreshAsync()
    {
        CancellationTokenSource mine;
        lock (gate)
        {
            lookup?.Cancel();
            lookup = mine = new CancellationTokenSource();
        }

        try
        {
            var found = new List<LaunchConfiguration>();
            var context = new DebugAdapterContext(workspace, logger);
            foreach (var definition in catalog.All)
            {
                await Collect(definition, context, found, mine.Token).ConfigureAwait(false);
            }

            if (!mine.IsCancellationRequested)
            {
                suggested = found;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // A newer lookup replaced this one.
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        catalog.Changed -= Refresh;
        workspace.Changed -= Refresh;
        lock (gate)
        {
            lookup?.Cancel();
        }
    }

    async Task Collect(DebugAdapterDefinition definition, DebugAdapterContext context, List<LaunchConfiguration> found,
        CancellationToken cancellation)
    {
        var templates = new List<DebugConfigurationTemplate>();
        if (definition is IDebugConfigurationSource source)
        {
            try
            {
                templates.AddRange(await source.GetConfigurationsAsync(context, cancellation).ConfigureAwait(false));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(
                    "{Adapter} could not suggest configurations: {Reason}", definition.DisplayName, error.Message);
            }
        }

        templates.AddRange(definition.Templates);
        foreach (var template in templates)
        {
            var configuration = LaunchConfiguration.FromTemplate(template, definition.Id);
            if (found.TrueForAll(other => other.Name != configuration.Name))
            {
                found.Add(configuration);
            }
        }
    }

    string Unique(string name)
    {
        var taken = settings.Configurations.Select(static configuration => configuration.Name).ToHashSet();
        var candidate = name;
        for (var number = 2; taken.Contains(candidate); number++)
        {
            candidate = $"{name} {number}";
        }

        return candidate;
    }

    void Persist()
    {
        editor?.NotifyChanged(DebugSettings.PageId);
        Changed?.Invoke();
    }
}
