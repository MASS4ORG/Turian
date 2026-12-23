using System.Text;

namespace Gaya.TextEditor.Dap;

/// <summary>
/// The Run and Debug panel: the launch configuration picker, the buttons that start, continue, pause, step, restart and stop,
/// what the session says, and a form for the selected configuration once it is kept with the workspace.
/// </summary>
/// <param name="controller">The debugging the buttons drive.</param>
public sealed class RunDebugPanel(DebugController controller) : IPanel
{
    const string Prefix = DebugPanelIds.RunAndDebug;

    LaunchConfiguration? argumentsOf;
    string argumentsText = string.Empty;
    int? pickedIndex;

    LaunchConfigurations Configurations => controller.Configurations;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        var theme = ThemeTokens.Current;
        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap))
                   .Padding(theme.Scale(theme.Gap)).Enter())
        {
            gui.ScrollY();
            Picker(gui);
            Toolbar(gui, theme);
            if (controller.Status.Length > 0)
            {
                gui.Label(controller.Status, id: Prefix + "/status");
            }

            Form(gui, theme);
        }
    }

    void Picker(Gui gui)
    {
        var available = Configurations.Available;
        var current = Math.Max(0, available.ToList().IndexOf(Configurations.Selected!));
        var index = available.Count == 0 ? -1 : current;
        Content[] names = [.. available.Select(static configuration => (Content)configuration.Name)];
        var next = index;
        gui.Dropdown(names, ref next, placeholder: "No launch configuration", enabled: !controller.IsActive,
            id: Prefix + "/pick").ExpandWidth();
        if (gui.Pass == Pass.Pass1Build)
        {
            pickedIndex = next >= 0 && next != index ? next : null;
        }
        else if (pickedIndex is { } picked && picked < available.Count)
        {
            pickedIndex = null;
            Configurations.Select(available[picked]);
        }
    }

    void Toolbar(Gui gui, ThemeTokens theme)
    {
        var phase = controller.Phase;
        using (gui.Node(Size.Expand(), Size.FitContent()).Direction(Axis.Horizontal)
                   .Gap(theme.Scale(theme.Gap / 2f)).Enter())
        {
            var canStart = phase == DebugPhase.Stopped
                || (phase == DebugPhase.Idle && Configurations.Selected is not null);
            if (gui.Button(phase == DebugPhase.Stopped ? "Continue" : "Start", enabled: canStart, classes: ["primary"],
                id: Prefix + "/start"))
            {
                _ = phase == DebugPhase.Stopped
                    ? controller.ContinueAsync()
                    : controller.StartAsync(Configurations.Selected!);
            }

            if (gui.Button("Pause", enabled: controller.CanPause, id: Prefix + "/pause"))
            {
                _ = controller.PauseAsync();
            }

            if (gui.Button("Step Over", enabled: phase == DebugPhase.Stopped, id: Prefix + "/over"))
            {
                _ = controller.StepOverAsync();
            }

            if (gui.Button("Step Into", enabled: phase == DebugPhase.Stopped, id: Prefix + "/into"))
            {
                _ = controller.StepIntoAsync();
            }

            if (gui.Button("Step Out", enabled: phase == DebugPhase.Stopped, id: Prefix + "/out"))
            {
                _ = controller.StepOutAsync();
            }

            if (gui.Button("Restart", enabled: controller.IsActive && controller.LastConfiguration is not null,
                id: Prefix + "/restart"))
            {
                _ = controller.RestartAsync();
            }

            if (gui.Button("Stop", enabled: controller.IsActive, id: Prefix + "/stop"))
            {
                _ = controller.StopAsync();
            }
        }
    }

    void Form(Gui gui, ThemeTokens theme)
    {
        var selected = Configurations.Selected;
        if (selected is null)
        {
            var type = controller.AdapterTypes.FirstOrDefault();
            if (gui.Button("Add Configuration", enabled: type is not null, id: Prefix + "/add") && type is not null)
            {
                Configurations.Add(type);
            }

            return;
        }

        if (!Configurations.IsSaved(selected))
        {
            gui.Label("This configuration is a suggestion. Keep it with the workspace to edit it.",
                id: Prefix + "/suggested");
            if (gui.Button("Keep and Edit", id: Prefix + "/keep"))
            {
                Configurations.Keep(selected);
            }

            return;
        }

        var editable = !controller.IsActive;
        Field(gui, "Name", selected.Name, value => selected.Name = value, selected, editable);
        Field(gui, "Program", selected.Program, value => selected.Program = value, selected, editable);
        if (!ReferenceEquals(argumentsOf, selected))
        {
            argumentsOf = selected;
            argumentsText = ArgumentText.Join(selected.Args);
        }

        var arguments = argumentsText;
        Field(gui, "Arguments", arguments, value =>
        {
            argumentsText = value;
            selected.Args = [.. ArgumentText.Split(value)];
        }, selected, editable);
        Field(gui, "Working directory", selected.Cwd, value => selected.Cwd = value, selected, editable);
        Field(gui, "Task before launch", selected.PreLaunchTask, value => selected.PreLaunchTask = value, selected,
            editable);
        if (selected.IsAttach)
        {
            Field(gui, "Process id", selected.ProcessId, value => selected.ProcessId = value, selected, editable);
        }

        var stop = selected.StopAtEntry;
        if (gui.Checkbox(ref stop, "Stop at entry", enabled: editable, id: Prefix + "/stopAtEntry").Changed)
        {
            selected.StopAtEntry = stop;
            Configurations.Edited(selected);
        }

        if (gui.Button("Remove Configuration", enabled: editable, id: Prefix + "/remove"))
        {
            Configurations.Remove(selected);
        }
    }

    void Field(Gui gui, string label, string value, Action<string> set, LaunchConfiguration configuration, bool enabled)
    {
        gui.Label(label, id: $"{Prefix}/{label}/label");
        var edited = value;
        gui.TextInput(ref edited, label, enabled: enabled, id: $"{Prefix}/{label}").ExpandWidth();
        if (!string.Equals(edited, value, StringComparison.Ordinal))
        {
            set(edited);
            Configurations.Edited(configuration);
        }
    }
}

/// <summary>Reads and writes a program's arguments as one line, the way a command line does: spaces separate them and double
/// quotes keep spaces inside one.</summary>
public static class ArgumentText
{
    /// <summary>Splits a line into arguments.</summary>
    public static IReadOnlyList<string> Split(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var arguments = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        var started = false;
        foreach (var character in line)
        {
            if (character == '"')
            {
                quoted = !quoted;
                started = true;
            }
            else if (char.IsWhiteSpace(character) && !quoted)
            {
                if (started)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    started = false;
                }
            }
            else
            {
                current.Append(character);
                started = true;
            }
        }

        if (started)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }

    /// <summary>Joins arguments into a line that <see cref="Split"/> reads back as the same arguments.</summary>
    public static string Join(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return string.Join(' ', arguments.Select(static argument =>
            argument.Length == 0 || argument.Any(static character => char.IsWhiteSpace(character) || character == '"')
                ? $"\"{argument.Replace("\"", string.Empty, StringComparison.Ordinal)}\""
                : argument));
    }
}
