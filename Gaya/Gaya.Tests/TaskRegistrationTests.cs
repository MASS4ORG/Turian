namespace Gaya.Tests;

/// <summary>The host contributes the task panel, commands, menu entries and the one shortcut that is free everywhere.</summary>
public sealed class TaskRegistrationTests
{
    static readonly string[] CommandIds =
    [
        TaskCommands.RunTask, TaskCommands.RunBuild, TaskCommands.RunApplication, TaskCommands.RunTest,
        TaskCommands.Terminate,
    ];

    /// <summary>Every task command is in the palette and the Run menu, and the panel can be reopened from View.</summary>
    [Fact]
    public void CommandsPanelAndMenuEntriesAreContributed()
    {
        using var application = PluginHost.Load([], NullLogger.Instance);

        Assert.All(CommandIds, id => Assert.NotNull(application.Commands.Find(id)));
        string[] titles = ["Tasks: Run Build Task", "Run Without Debugging", "Tasks: Run Task…", "Tasks: Run Test Task",
            "Tasks: Terminate Task"];
        Assert.Equal(titles.Order(StringComparer.Ordinal),
            CommandIds.Select(id => application.Commands.Find(id)!.Title).Order(StringComparer.Ordinal));
        var run = application.Menus.ItemsFor(MenuIds.Run).Select(static item => item.CommandId).ToList();
        Assert.All(CommandIds, id => Assert.Contains(id, run));
        var panel = Assert.Single(application.Panels.All, static panel => panel.Id == TaskCommands.PanelId);
        Assert.False(panel.OpenByDefault);
        Assert.Equal(PanelPlacement.Bottom, panel.DefaultPlacement);
        Assert.Contains(application.Chrome.All, static item => item.Id == "gaya.tasks.picker" && item.Slot == ChromeSlot.Overlay);
    }

    /// <summary>Terminate is available only while a task runs.</summary>
    [Fact]
    public async Task TerminateNeedsARunningTask()
    {
        using var application = PluginHost.Load([], NullLogger.Instance);
        var terminate = application.Commands.Find(TaskCommands.Terminate)!;
        var runner = application.Services.GetRequiredService<TaskRunner>();

        Assert.False(terminate.CanExecute!(application.Services));

        var run = runner.Start(TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep()));
        Assert.True(terminate.CanExecute(application.Services));
        terminate.Execute(application.Services);
        await TaskTestProcesses.Finished(run);

        Assert.True(run.WasTerminated);
        Assert.False(terminate.CanExecute(application.Services));
    }

    /// <summary>Ctrl+F5 runs the application; build stays palette-only because Ctrl+Shift+B is already taken downstream.</summary>
    [Fact]
    public void OnlyRunWithoutDebuggingHasAShortcut()
    {
        using var application = PluginHost.Load([], NullLogger.Instance);

        Assert.Contains("F5", application.Shortcuts.DisplayFor(TaskCommands.RunApplication), StringComparison.Ordinal);
        Assert.Equal(string.Empty, application.Shortcuts.DisplayFor(TaskCommands.RunBuild));
        Assert.Empty(application.Shortcuts.Conflicts);
    }

    /// <summary>A command asks the launcher for its group, so the picker or the default task follows.</summary>
    [Fact]
    public void CommandsRequestTheirGroupFromTheLauncher()
    {
        using var application = PluginHost.Load([], NullLogger.Instance);
        var launcher = application.Services.GetRequiredService<TaskLauncher>();

        application.Commands.Find(TaskCommands.RunTask)!.Execute(application.Services);
        Assert.True(launcher.IsOpen);
        launcher.Close();

        application.Commands.Find(TaskCommands.RunBuild)!.Execute(application.Services);
        Assert.True(launcher.IsLoading);
        Assert.False(launcher.IsOpen);
        launcher.Close();
    }
}
