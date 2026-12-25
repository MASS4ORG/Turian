namespace Gaya.Tests;

/// <summary>The default workspace context holds the open folder and raises its event only for a real change.</summary>
public sealed class WorkspaceContextTests
{
    readonly WorkspaceContext context = new();

    static IReadOnlyDictionary<string, string> Properties(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(static pair => pair.Key, static pair => pair.Value);

    /// <summary>A new context has no folder and no properties.</summary>
    [Fact]
    public void StartsEmpty()
    {
        Assert.Null(context.RootPath);
        Assert.Empty(context.Properties);
    }

    /// <summary>What was set can be read, and the properties are a copy the caller cannot change afterwards.</summary>
    [Fact]
    public void SetStoresACopy()
    {
        var source = new Dictionary<string, string> { [WorkspaceProperties.DotnetSolution] = "/a/b.slnx" };

        context.Set("/a", source);
        source["other"] = "value";

        Assert.Equal("/a", context.RootPath);
        Assert.Equal("/a/b.slnx", context.Properties[WorkspaceProperties.DotnetSolution]);
        Assert.Single(context.Properties);
    }

    /// <summary>A change of root, a new property or a changed value raises the event once.</summary>
    [Fact]
    public void ARealChangeRaisesChanged()
    {
        var raised = 0;
        context.Changed += () => raised++;

        context.Set("/a", Properties());
        context.Set("/b", Properties());
        context.Set("/b", Properties(("k", "1")));
        context.Set("/b", Properties(("k", "2")));
        context.Set("/b", Properties(("other", "2")));
        context.Set(null, Properties());

        Assert.Equal(6, raised);
    }

    /// <summary>Setting the same root and properties again says nothing.</summary>
    [Fact]
    public void ARepeatedSetRaisesNothing()
    {
        context.Set("/a", Properties(("k", "1")));
        var raised = 0;
        context.Changed += () => raised++;

        context.Set("/a", Properties(("k", "1")));
        context.Set("/a", new Dictionary<string, string> { ["k"] = "1" });

        Assert.Equal(0, raised);
    }

    /// <summary>The event handler sees the new state.</summary>
    [Fact]
    public void HandlersSeeTheNewState()
    {
        string? seen = null;
        context.Changed += () => seen = context.RootPath;

        context.Set("/a", Properties());

        Assert.Equal("/a", seen);
    }

    /// <summary>Missing properties are refused.</summary>
    [Fact]
    public void NullPropertiesAreRefused() =>
        Assert.Throws<ArgumentNullException>(() => context.Set("/a", null!));

    /// <summary>The host registers the context and both catalogs, and a host can replace them.</summary>
    [Fact]
    public void TheHostRegistersTheServicesAndTheyCanBeReplaced()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        var shared = app.Services.GetRequiredService<IWorkspaceContext>();

        Assert.IsType<WorkspaceContext>(shared);
        Assert.Same(shared, app.Services.GetRequiredService<IWorkspaceContext>());
        Assert.IsType<LanguageServerCatalog>(app.Services.GetRequiredService<ILanguageServerCatalog>());
        Assert.IsType<DebugAdapterCatalog>(app.Services.GetRequiredService<IDebugAdapterCatalog>());

        var replacement = Substitute.For<IWorkspaceContext>();
        using var replaced = PluginHost.Load([], NullLogger.Instance,
            services => services.AddSingleton(replacement));

        Assert.Same(replacement, replaced.Services.GetRequiredService<IWorkspaceContext>());
    }

    /// <summary>The workspace settings scope follows the open folder, so a plain folder has one like a project does.</summary>
    [Fact]
    public void TheWorkspaceSettingsFollowTheOpenFolder()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        var settings = app.Services.GetRequiredService<IEditorSettings>();
        var folder = Path.Combine(Path.GetTempPath(), $"gaya-workspace-{Guid.NewGuid():N}");
        Assert.False(settings.HasWorkspace);

        ((IWorkspaceContextWriter)app.Services.GetRequiredService<IWorkspaceContext>()).Set(folder, Properties());

        Assert.True(settings.HasWorkspace);
        Assert.StartsWith(folder, settings.PathFor(SettingsScope.Workspace), StringComparison.Ordinal);
    }

    /// <summary>Clearing the workspace releases its settings, and reopening the same folder binds them again.</summary>
    [Fact]
    public void ClearingTheWorkspaceUnbindsItsSettings()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        var settings = app.Services.GetRequiredService<IEditorSettings>();
        var writer = (IWorkspaceContextWriter)app.Services.GetRequiredService<IWorkspaceContext>();
        var folder = Path.Combine(Path.GetTempPath(), $"gaya-workspace-{Guid.NewGuid():N}");
        writer.Set(folder, Properties());

        writer.Set(null, Properties());

        Assert.False(settings.HasWorkspace);
        writer.Set(folder, Properties());
        Assert.True(settings.HasWorkspace);
    }
}
