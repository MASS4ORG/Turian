using KeyModifiers = Gaya.Sdk.KeyModifiers;

namespace Gaya.TextEditor.Dap;

/// <summary>The ids of the debugger's panels, which are also the ids of the commands that show them.</summary>
public static class DebugPanelIds
{
    /// <summary>Starts, stops and steps, and picks and edits the launch configurations.</summary>
    public const string RunAndDebug = "gaya.debug.run";

    /// <summary>The threads and their frames.</summary>
    public const string CallStack = "gaya.debug.callStack";

    /// <summary>The variables of the selected frame.</summary>
    public const string Variables = "gaya.debug.variables";

    /// <summary>The watch expressions.</summary>
    public const string Watch = "gaya.debug.watch";

    /// <summary>The breakpoints and exception filters.</summary>
    public const string Breakpoints = "gaya.debug.breakpoints";

    /// <summary>The adapter's output and the expression prompt.</summary>
    public const string Console = "gaya.debug.console";
}

/// <summary>The ids of the debugger's commands.</summary>
public static class DebugCommandIds
{
    /// <summary>Starts debugging the selected configuration, or continues a stopped program.</summary>
    public const string Start = "gaya.debug.start";

    /// <summary>Ends the session.</summary>
    public const string Stop = "gaya.debug.stop";

    /// <summary>Ends the session and starts it again.</summary>
    public const string Restart = "gaya.debug.restart";

    /// <summary>Asks the running program to stop.</summary>
    public const string Pause = "gaya.debug.pause";

    /// <summary>Runs to the next line of the same method.</summary>
    public const string StepOver = "gaya.debug.stepOver";

    /// <summary>Runs into the call on the current line.</summary>
    public const string StepInto = "gaya.debug.stepInto";

    /// <summary>Runs until the current method returns.</summary>
    public const string StepOut = "gaya.debug.stepOut";

    /// <summary>Puts a breakpoint on the caret's line or takes it away.</summary>
    public const string ToggleBreakpoint = "gaya.debug.toggleBreakpoint";

    /// <summary>Runs to the caret's line.</summary>
    public const string RunToCursor = "gaya.debug.runToCursor";

    /// <summary>Asks which launch configuration starts debugging.</summary>
    public const string SelectConfiguration = "gaya.debug.selectConfiguration";

    /// <summary>Adds a breakpoint with a condition on the caret's line.</summary>
    public const string AddConditionalBreakpoint = "gaya.debug.addConditionalBreakpoint";

    /// <summary>Adds a breakpoint that logs a message on the caret's line.</summary>
    public const string AddLogpoint = "gaya.debug.addLogpoint";

    /// <summary>Removes every breakpoint.</summary>
    public const string RemoveAllBreakpoints = "gaya.debug.removeAllBreakpoints";
}

/// <summary>Registers the debugger's commands, their Run menu entries and their shortcuts. The keys F5, F6 and F10 are shared
/// with whatever else the studio binds to them, which wins while it can run.</summary>
static class DebugCommands
{
    const string Debug = "1-debug";
    const string Breakpoints = "2-breakpoints";

    internal static void Register(IPluginContext context)
    {
        var commands = context.Commands;
        Run(context, Debug, 0, new CommandDescriptor(DebugCommandIds.Start, "Debug: Start Debugging",
            static provider => _ = Start(provider),
            static provider => CanStart(provider.GetRequiredService<DebugController>()))
        {
            MenuLabel = "Start Debugging",
            DynamicLabel = static provider => provider.GetRequiredService<DebugController>().IsStopped
                ? "Continue" : "Start Debugging",
        });
        Run(context, Debug, 1, Controller(DebugCommandIds.Stop, "Debug: Stop Debugging", "Stop Debugging",
            static controller => controller.StopAsync(), static controller => controller.IsActive));
        Run(context, Debug, 2, Controller(DebugCommandIds.Restart, "Debug: Restart Debugging", "Restart Debugging",
            static controller => controller.RestartAsync(),
            static controller => controller.IsActive && controller.LastConfiguration is not null));
        Run(context, Debug, 3, Controller(DebugCommandIds.Pause, "Debug: Pause", "Pause",
            static controller => controller.PauseAsync(), static controller => controller.CanPause));
        Run(context, Debug, 4, Controller(DebugCommandIds.StepOver, "Debug: Step Over", "Step Over",
            static controller => controller.StepOverAsync(), static controller => controller.IsStopped));
        Run(context, Debug, 5, Controller(DebugCommandIds.StepInto, "Debug: Step Into", "Step Into",
            static controller => controller.StepIntoAsync(), static controller => controller.IsStopped));
        Run(context, Debug, 6, Controller(DebugCommandIds.StepOut, "Debug: Step Out", "Step Out",
            static controller => controller.StepOutAsync(), static controller => controller.IsStopped));
        Run(context, Debug, 7, new CommandDescriptor(DebugCommandIds.SelectConfiguration,
            "Debug: Select Launch Configuration...",
            static provider => provider.GetRequiredService<ConfigurationPicker>().Open())
        {
            MenuLabel = "Select Launch Configuration...",
        });

        Run(context, Breakpoints, 0, Editor(DebugCommandIds.ToggleBreakpoint, "Debug: Toggle Breakpoint",
            "Toggle Breakpoint", static (provider, path, line) =>
                provider.GetRequiredService<DebugController>().ToggleBreakpoint(path, line)));
        Run(context, Breakpoints, 1, new CommandDescriptor(DebugCommandIds.RunToCursor, "Debug: Run to Cursor",
            static provider => AtCaret(provider, static (services, path, line) =>
                _ = services.GetRequiredService<DebugController>().RunToLineAsync(path, line)),
            static provider => provider.GetRequiredService<DebugController>().IsStopped && Caret(provider) is not null)
        {
            MenuLabel = "Run to Cursor",
        });
        Run(context, Breakpoints, 2, Editor(DebugCommandIds.AddConditionalBreakpoint,
            "Debug: Add Conditional Breakpoint...", "Add Conditional Breakpoint...", static (provider, path, line) =>
                provider.GetRequiredService<BreakpointMenu>().Edit(path, line, BreakpointEdit.Condition)));
        Run(context, Breakpoints, 3, Editor(DebugCommandIds.AddLogpoint, "Debug: Add Logpoint...", "Add Logpoint...",
            static (provider, path, line) =>
                provider.GetRequiredService<BreakpointMenu>().Edit(path, line, BreakpointEdit.LogMessage)));
        Run(context, Breakpoints, 4, new CommandDescriptor(DebugCommandIds.RemoveAllBreakpoints,
            "Debug: Remove All Breakpoints", static provider => provider.GetRequiredService<BreakpointStore>().Clear(),
            static provider => provider.GetRequiredService<BreakpointStore>().Paths.Count > 0)
        {
            MenuLabel = "Remove All Breakpoints",
        });

        Panel(commands, DebugPanelIds.RunAndDebug, "View: Run and Debug");
        Panel(commands, DebugPanelIds.CallStack, "View: Call Stack");
        Panel(commands, DebugPanelIds.Variables, "View: Variables");
        Panel(commands, DebugPanelIds.Watch, "View: Watch");
        Panel(commands, DebugPanelIds.Breakpoints, "View: Breakpoints");
        Panel(commands, DebugPanelIds.Console, "View: Debug Console");
        Shortcuts(context.Shortcuts);
    }

    static void Shortcuts(IShortcutRegistry shortcuts)
    {
        Bind(shortcuts, DebugCommandIds.Start, KeyboardKey.F5, KeyModifiers.None, fallback: true);
        Bind(shortcuts, DebugCommandIds.Stop, KeyboardKey.F5, KeyModifiers.Shift);
        Bind(shortcuts, DebugCommandIds.Restart, KeyboardKey.F5, KeyModifiers.Ctrl | KeyModifiers.Shift);
        Bind(shortcuts, DebugCommandIds.Pause, KeyboardKey.F6, KeyModifiers.None, fallback: true);
        Bind(shortcuts, DebugCommandIds.StepOver, KeyboardKey.F10, KeyModifiers.None, fallback: true);
        Bind(shortcuts, DebugCommandIds.StepInto, KeyboardKey.F11, KeyModifiers.None);
        Bind(shortcuts, DebugCommandIds.StepOut, KeyboardKey.F11, KeyModifiers.Shift);
        Bind(shortcuts, DebugCommandIds.ToggleBreakpoint, KeyboardKey.F9, KeyModifiers.None);
        Bind(shortcuts, DebugCommandIds.RunToCursor, KeyboardKey.F10, KeyModifiers.Ctrl);
    }

    static void Bind(IShortcutRegistry shortcuts, string command, KeyboardKey key, KeyModifiers modifiers,
        bool fallback = false) =>
        shortcuts.Add(new KeyBinding(command, key, modifiers) { WorksInTextInput = true, IsFallback = fallback });

    static bool CanStart(DebugController controller) => controller.Phase switch
    {
        DebugPhase.Stopped => true,
        DebugPhase.Idle => controller.Configurations.Selected is not null,
        _ => false,
    };

    static async Task Start(IServiceProvider provider)
    {
        var controller = provider.GetRequiredService<DebugController>();
        if (controller.IsStopped)
        {
            await controller.ContinueAsync().ConfigureAwait(false);
        }
        else if (controller.Configurations.Selected is { } configuration)
        {
            await controller.StartAsync(configuration).ConfigureAwait(false);
        }
    }

    static CommandDescriptor Controller(string id, string title, string menuLabel, Func<DebugController, Task> run,
        Func<DebugController, bool> can) =>
        new(id, title, provider => _ = run(provider.GetRequiredService<DebugController>()),
            provider => can(provider.GetRequiredService<DebugController>()))
        { MenuLabel = menuLabel };

    static CommandDescriptor Editor(
        string id, string title, string menuLabel, Action<IServiceProvider, string, int> act) =>
        new(id, title, provider => AtCaret(provider, act), static provider => Caret(provider) is not null)
        {
            MenuLabel = menuLabel,
        };

    // The one-based line the caret of the active text document is on, with its file.
    static void AtCaret(IServiceProvider provider, Action<IServiceProvider, string, int> act)
    {
        if (Caret(provider) is { } caret)
        {
            act(provider, caret.Path, caret.Line);
        }
    }

    internal static (string Path, int Line)? Caret(IServiceProvider provider)
    {
        if (provider.GetService<IDocumentService>()?.Active is not { Kind: TextDocumentKind.KindId } active
            || provider.GetService<OpenTextDocuments>()?.Find(active.Id) is not { } document)
        {
            return null;
        }

        var state = document.State;
        return (document.SourcePath, state.Document.Buffer.LineOf(state.Document.Primary.Caret) + 1);
    }

    static void Run(IPluginContext context, string group, int order, CommandDescriptor command)
    {
        context.Commands.Register(command);
        context.Menus.Add(new MenuItemDescriptor(MenuIds.Run, command.Id, group, order));
    }

    static void Panel(ICommandRegistry commands, string panelId, string title) =>
        commands.Register(new CommandDescriptor(panelId, title,
            provider => provider.GetRequiredService<IShellHost>().ShowPanel(panelId)));
}
