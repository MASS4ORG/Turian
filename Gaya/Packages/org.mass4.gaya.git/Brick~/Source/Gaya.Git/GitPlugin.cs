using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Gaya.Git;

/// <summary>
/// The studio's Git integration: the model, its panel, the branch selector and the commands that drive them.
/// </summary>
[Plugin("gaya.git", "Git")]
public sealed class GitPlugin : IPlugin
{
    /// <inheritdoc />
    public void Configure(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var (services, logger) = (context.Services, context.Logger);
        services.TryAddSingleton(sp => new GitModel(sp.GetRequiredService<IWorkspaceContext>(), logger, null,
            sp.GetService<IUnsavedDocuments>(), notifications: sp.GetService<INotifications>()));
        services.TryAddSingleton<ICommittedFiles>(static sp => sp.GetRequiredService<GitModel>());
        services.TryAddSingleton<IStagedFiles>(static sp => sp.GetRequiredService<GitModel>());
        services.TryAddSingleton<IWorkspaceFiles>(static sp => sp.GetRequiredService<GitModel>());
        context.Settings.Register(new SourceControlSettings());

        // After the project switcher, which every host registers with the default order.
        context.Chrome.Register(new ChromeDescriptor(GitBranchChrome.ChromeId, ChromeSlot.MenuBarStart,
            static sp => new GitBranchChrome(sp.GetRequiredService<GitModel>(),
                sp.GetRequiredService<IWorkspaceContext>(), sp.GetRequiredService<IWorkspaceOpener>(),
                sp.GetService<IShellLocalization>()), Order: 10));
        context.Panels.Register(new PanelDescriptor(GitCommands.SourceControlPanelId, L("Source Control"), PanelPlacement.Left,
            static sp => new SourceControlPanel(sp.GetRequiredService<GitModel>(), sp.GetService<ISourceOpener>(),
                sp.GetService<IShellHost>(), sp.GetRequiredService<ILogger>(), sp.GetService<IShellLocalization>(),
                sp.GetService<IDiffOpener>(), sp.GetRequiredService<IEditorSettings>()))
        { OpenByDefault = false, ViewMenuPath = ["Workspace"] });
        var commands = context.Commands;
        commands.Register(new CommandDescriptor(GitCommands.ShowChanges, L("Git: Show Source Control"),
            static sp => Show(sp, GitTab.Changes)));
        commands.Register(new CommandDescriptor(GitCommands.ShowHistory, L("Git: Show History"),
            static sp => Show(sp, GitTab.History)));
        commands.Register(Command(GitCommands.Refresh, L("Git: Refresh"), static model => model.RefreshAsync()));
        commands.Register(Command(GitCommands.StageAll, L("Git: Stage All Changes"),
            static model => model.StageAllAsync(),
            static model => model.State.Status?.Changes.Any(static change => change.Area != GitArea.Staged) == true));
        commands.Register(Command(GitCommands.Commit, L("Git: Commit"),
            static model => model.CommitAsync(model.CommitMessage),
            static model => model.CanCommit(model.CommitMessage)));
        commands.Register(new CommandDescriptor(GitCommands.Branches, L("Git: Switch or Create Branch…"),
            static sp => sp.GetRequiredService<GitModel>().RequestBranchPicker(),
            static sp => sp.GetRequiredService<GitModel>().State.Phase == GitPhase.Ready));
        commands.Register(Command(GitCommands.Fetch, L("Git: Fetch"), static model => model.FetchAsync()));
        commands.Register(Command(GitCommands.Pull, L("Git: Pull"), static model => model.PullAsync()));
        commands.Register(Command(GitCommands.Push, L("Git: Push"), static model => model.PushAsync()));
        commands.Register(new CommandDescriptor(GitCommands.Cancel, L("Git: Cancel Operation"),
            static sp => sp.GetRequiredService<GitModel>().CancelOperation(),
            static sp => sp.GetRequiredService<GitModel>().Activity is not null));
    }

    static void Show(IServiceProvider services, GitTab tab)
    {
        services.GetRequiredService<GitModel>().RequestTab(tab);
        services.GetRequiredService<IShellHost>().ShowPanel(GitCommands.SourceControlPanelId);
    }

    // A command that starts an operation: available when a repository is open and nothing else is running.
    static CommandDescriptor Command(string id, string title, Func<GitModel, Task> run,
        Func<GitModel, bool>? canRun = null) => new(id, title, sp => _ = run(sp.GetRequiredService<GitModel>()),
        sp =>
        {
            var model = sp.GetRequiredService<GitModel>();
            return model.State is { Phase: GitPhase.Ready, Status: not null } && model.Activity is null
                && (canRun?.Invoke(model) ?? true);
        });
}
