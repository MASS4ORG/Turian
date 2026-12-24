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

    /// <summary>In the panel, Ctrl+C stops the shown task only and Ctrl+X closes its finished tab.</summary>
    [Fact]
    public async Task ThePanelsKeysStopAndCloseTheShownTask()
    {
        using var application = PluginHost.Load([typeof(GayaShellPlugin).Assembly], NullLogger.Instance);
        var runner = application.Services.GetRequiredService<TaskRunner>();
        var other = runner.Start(TaskTestProcesses.Define("other", TaskTestProcesses.Sleep()));
        var shown = runner.Start(TaskTestProcesses.Define("shown", TaskTestProcesses.Sleep()));

        Assert.Null(Pressed(application, KeyboardKey.C, ShortcutContexts.Global));
        Assert.Equal(ShellCommands.CloseTab, Pressed(application, KeyboardKey.X, ShortcutContexts.Global));
        var close = application.Commands.Find(Pressed(application, KeyboardKey.X, TaskCommands.PanelId)!)!;
        Assert.Equal(TaskCommands.CloseShown, close.Id);
        Assert.False(close.CanExecute!(application.Services));

        application.Commands.Find(Pressed(application, KeyboardKey.C, TaskCommands.PanelId)!)!
            .Execute(application.Services);
        await TaskTestProcesses.Finished(shown);
        Assert.True(shown.WasTerminated);
        Assert.True(other.IsRunning);

        Assert.True(close.CanExecute(application.Services));
        close.Execute(application.Services);
        Assert.Same(other, Assert.Single(runner.Runs));
        Assert.Empty(application.Shortcuts.Conflicts);
    }

    static string? Pressed(GayaApplication application, KeyboardKey key, string panelId)
    {
        var input = Substitute.For<IInputHandler>();
        input.IsKeyDown(KeyboardKey.LeftControl).Returns(true);
        input.IsKeyPressed(key).Returns(true);
        return application.Shortcuts.Dispatch(input, panelId);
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
