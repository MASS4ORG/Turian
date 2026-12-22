namespace Gaya.Tests;

/// <summary>Checks that every host exposes the source-control workflow through its contribution registries.</summary>
public sealed class SourceControlRegistrationTests
{
    /// <summary>Git panels and operations are available without loading an engine or language brick.</summary>
    [Fact]
    public void GitWorkflowIsRegisteredByTheGenericHost()
    {
        using var application = PluginHost.Load([], NullLogger.Instance);
        var descriptor = Assert.Single(application.Panels.All, static panel =>
            panel.Id.StartsWith("gaya.git.", StringComparison.Ordinal));
        Assert.Equal(GitCommands.SourceControlPanelId, descriptor.Id);
        Assert.NotNull(descriptor.Factory(application.Services));

        string[] operations = [GitCommands.ShowChanges, GitCommands.ShowHistory,
            GitCommands.Refresh, GitCommands.StageAll, GitCommands.Commit, GitCommands.Fetch,
            GitCommands.Pull, GitCommands.Push, GitCommands.Branches, GitCommands.Cancel];
        Assert.All(operations, id => Assert.NotNull(application.Commands.Find(id)));
        Assert.DoesNotContain(application.Menus.DeclaredMenus, static menu => menu.Label == "Git");
        Assert.Empty(application.Shortcuts.Conflicts);
        Assert.Contains(application.Settings.Pages, static page => page.Id == SourceControlSettings.PageId);
        Assert.Same(application.Services.GetService<GitModel>(), application.Services.GetService<ICommittedFiles>());
        Assert.Same(application.Services.GetService<GitModel>(), application.Services.GetService<IStagedFiles>());
        Assert.Equal(GitBranchChrome.ChromeId, application.Chrome.For(ChromeSlot.MenuBarStart).Last().Id);
    }
}
