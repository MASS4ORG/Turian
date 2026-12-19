namespace Gaya.Plugin.Turian;

/// <summary>Connects continuous, focus-scoped shortcut bindings to camera movement directions.</summary>
sealed class SceneNavigationBindings(IShortcutService shortcuts, IFocusTracker focus)
{
    internal static readonly (string Id, string Title, KeyboardKey Key)[] Directions =
    [
        ("forward", L("Scene View: Move Camera Forward"), KeyboardKey.Up),
        ("backward", L("Scene View: Move Camera Backward"), KeyboardKey.Down),
        ("left", L("Scene View: Move Camera Left"), KeyboardKey.Left),
        ("right", L("Scene View: Move Camera Right"), KeyboardKey.Right),
        ("up", L("Scene View: Move Camera Up"), KeyboardKey.Unknown),
        ("down", L("Scene View: Move Camera Down"), KeyboardKey.Unknown)
    ];

    /// <summary>Returns the stable command id of a camera movement direction.</summary>
    public static string CommandId(int direction) => "gaya.turian.viewport.camera." + Directions[direction].Id;

    /// <summary>The command id of the key held to snap a dragged selection's vertex onto another object's.</summary>
    public const string VertexSnapCommandId = "gaya.turian.viewport.vertexSnap";

    /// <summary>Whether the vertex snap key is held while the Scene view is focused and input is not being edited.</summary>
    public bool IsVertexSnapHeld(IInputHandler input, bool editingText) => !editingText
        && focus.ActivePanelId == GayaPlugin.ViewportPanelId
        && shortcuts.IsHeld(VertexSnapCommandId, input, focus.ActivePanelId, KeyModifiers.Shift | KeyModifiers.Ctrl);

    /// <summary>Returns the user's current shortcut label for a Scene tool or navigation command.</summary>
    public string DisplayFor(string commandId) => shortcuts.DisplayFor(commandId);

    /// <summary>Populates movement directions only while Scene view is focused and input is not being edited.</summary>
    public void Read(IInputHandler input, HashSet<int> held, bool editingText)
    {
        held.Clear();
        if (editingText || focus.ActivePanelId != GayaPlugin.ViewportPanelId)
        {
            return;
        }

        for (var i = 0; i < Directions.Length; i++)
        {
            if (shortcuts.IsHeld(CommandId(i), input, focus.ActivePanelId, KeyModifiers.Shift))
            {
                held.Add(i);
            }
        }
    }

    /// <summary>Registers editable movement bindings and commands that nudge the camera from the palette.</summary>
    public static void Register(IPluginContext context)
    {
        for (var i = 0; i < Directions.Length; i++)
        {
            var direction = i;
            var definition = Directions[i];
            var id = CommandId(i);
            context.Commands.Register(new CommandDescriptor(id, definition.Title,
                services => (services.GetService<IPanelAccessor>()?.Panel(GayaPlugin.ViewportPanelId) as ScenePanel)
                    ?.MoveCamera(direction)));
            context.Shortcuts.Add(new KeyBinding(id, definition.Key, context: GayaPlugin.ViewportPanelId)
            {
                IsContinuous = true
            });
        }

        // Only held, never fired: the Scene view reads it while a Move drag is under way.
        context.Commands.Register(new CommandDescriptor(VertexSnapCommandId, L("Scene View: Vertex Snap (Hold)"),
            static _ => { }));
        context.Shortcuts.Add(new KeyBinding(VertexSnapCommandId, KeyboardKey.V, context: GayaPlugin.ViewportPanelId)
        {
            IsContinuous = true
        });
    }
}
