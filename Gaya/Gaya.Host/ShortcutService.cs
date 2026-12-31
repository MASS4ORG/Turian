namespace Gaya.Host;

/// <summary>
/// The overrides the user's settings file stores: command id to key sequence, where an empty
/// sequence means the user cleared the shortcut rather than never having touched it.
/// </summary>
[EditorSetting("Editor/Shortcuts", Id = ShortcutService.PageId, Hidden = true)]
public sealed class ShortcutOverrides
{
    /// <summary>Command id to the sequence bound to it, written the way a menu displays one.</summary>
    public Dictionary<string, string> Bindings { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Every contributed binding, the user's overrides on top, and the chord state machine the workbench
/// feeds key presses into. Overrides ride along in the user's settings file as a hidden page, so they
/// are persisted and restored by the same code every other editor setting uses.
/// </summary>
public sealed class ShortcutService : IShortcutService
{
    /// <summary>The settings page id the overrides are stored under.</summary>
    public const string PageId = "gaya.shortcuts";

    readonly ShortcutOverrides overrides = new();
    readonly List<KeyBinding> defaults = [];
    readonly IEditorSettings? settings;
    readonly ILogger log;

    KeyStroke pending = KeyStroke.None;

    /// <summary>
    /// Tells whether a command can run now, so a binding marked as a fallback gives way to a command that can. Null treats
    /// every command as able to run.
    /// </summary>
    public Func<string, bool>? CanExecute { get; set; }

    /// <summary>Creates the service and registers its hidden settings page, which restores the overrides.</summary>
    /// <param name="log">Where an unreadable stored sequence is reported.</param>
    /// <param name="settings">The settings the overrides are persisted in; null keeps them in memory.</param>
    public ShortcutService(ILogger log, IEditorSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(log);

        this.log = log;
        this.settings = settings;
        settings?.Register(overrides);
    }

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>The armed first stroke of a chord, shown in the status bar while it waits.</summary>
    public KeyStroke Pending => pending;

    /// <inheritdoc />
    public bool IsCapturing { get; set; }

    /// <inheritdoc />
    public string? RawKeyboardFocus { get; set; }

    KeyboardCaptureInput? keyboardCapture;
    bool KeyboardUnavailable => IsCapturing || keyboardCapture?.BlocksKeyboard == true;

    /// <inheritdoc />
    public IKeyboardCapture CaptureKeyboard(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        keyboardCapture?.Dispose();
        CancelPending();
        return keyboardCapture = new KeyboardCaptureInput(gui);
    }

    /// <inheritdoc />
    public void Add(KeyBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);

        var existing = defaults.FindIndex(b => b.CommandId == binding.CommandId && b.Context == binding.Context
                                               && b.Stroke == binding.Stroke && b.Second == binding.Second);
        if (existing >= 0)
        {
            defaults[existing] = binding;
        }
        else
        {
            defaults.Add(binding);
        }

        Changed?.Invoke();
    }

    /// <inheritdoc />
    public void Remove(string commandId)
    {
        if (defaults.RemoveAll(binding => binding.CommandId == commandId) > 0)
        {
            Changed?.Invoke();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ShortcutEntry> Entries =>
        [.. defaults.Select(binding => new ShortcutEntry(binding.CommandId, binding, Effective(binding)))
            .OrderBy(entry => entry.Context, StringComparer.Ordinal)
            .ThenBy(entry => entry.CommandId, StringComparer.Ordinal)];

    /// <inheritdoc />
    public string DisplayFor(string commandId) =>
        defaults.Where(binding => binding.CommandId == commandId)
            .Select(Effective)
            .FirstOrDefault(binding => binding is not null)?.Display ?? string.Empty;

    /// <inheritdoc />
    public bool IsHeld(string commandId, IInputHandler input, string activePanelId,
        KeyModifiers extraModifiers = KeyModifiers.None)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (KeyboardUnavailable || !pending.IsNone)
        {
            return false;
        }

        return HeldBindings(commandId, activePanelId).Any(binding => IsDown(binding, input, extraModifiers, activePanelId));
    }

    bool IsDown(KeyBinding binding, IInputHandler input, KeyModifiers extraModifiers, string activePanelId)
    {
        if (!MatchesHeld(input, binding.Stroke, extraModifiers))
        {
            return false;
        }

        var stroke = new KeyStroke(binding.Stroke.Key, HeldModifiers(input));
        var best = Best(entry => entry.Effective?.Stroke == stroke, activePanelId)
                   ?? Best(entry => entry.Effective?.Stroke == binding.Stroke, activePanelId);
        return best?.CommandId == binding.CommandId;
    }

    IEnumerable<KeyBinding> HeldBindings(string commandId, string activePanelId)
    {
        var declared = defaults.FindAll(binding => binding.CommandId == commandId && binding.IsContinuous
                                                   && binding.Context == activePanelId);
        if (declared.Count == 0)
        {
            declared = defaults.FindAll(binding => binding.CommandId == commandId && binding.IsContinuous
                                                   && ShortcutContexts.IsGlobal(binding.Context));
        }

        return declared.Select(Effective).OfType<KeyBinding>()
            .Where(static binding => binding.Second is null && !binding.Stroke.IsNone);
    }

    static bool MatchesHeld(IInputHandler input, KeyStroke stroke, KeyModifiers extraModifiers)
    {
        if (!input.IsKeyDown(stroke.Key))
        {
            return false;
        }

        var modifiers = HeldModifiers(input);
        var required = stroke.Modifiers;
        return (modifiers & required) == required && (modifiers & ~(required | extraModifiers)) == 0;
    }

    static KeyModifiers HeldModifiers(IInputHandler input)
    {
        var result = KeyModifiers.None;
        if (input.IsKeyDown(KeyboardKey.LeftControl) || input.IsKeyDown(KeyboardKey.RightControl))
        {
            result |= KeyModifiers.Ctrl;
        }

        if (input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift))
        {
            result |= KeyModifiers.Shift;
        }

        if (input.IsKeyDown(KeyboardKey.LeftAlt) || input.IsKeyDown(KeyboardKey.RightAlt))
        {
            result |= KeyModifiers.Alt;
        }

        return result;
    }

    /// <inheritdoc />
    public void Rebind(string commandId, KeyStroke stroke, KeyStroke? second = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        if (second is not null && defaults.Exists(binding => binding.CommandId == commandId && binding.IsContinuous))
        {
            throw new ArgumentException("Continuous shortcuts require a single stroke.", nameof(second));
        }

        overrides.Bindings[commandId] = stroke.IsNone
            ? string.Empty
            : new KeyBinding(commandId, stroke, second).Display;

        Persist();
    }

    /// <inheritdoc />
    public void Reset(string commandId)
    {
        if (!overrides.Bindings.Remove(commandId))
        {
            return;
        }

        Persist();
    }

    /// <inheritdoc />
    public void ResetAll()
    {
        if (overrides.Bindings.Count == 0)
        {
            return;
        }

        overrides.Bindings.Clear();
        Persist();
    }

    /// <inheritdoc />
    public IReadOnlyList<ShortcutConflict> Conflicts =>
        [.. Entries.Where(static entry => entry.Effective is not null)
            .GroupBy(static entry => (entry.Display, entry.Context))
            .Select(static group => new ShortcutConflict(group.Key.Display, group.Key.Context,
                [.. group.Select(static entry => entry.CommandId)]))
            .Concat(GlobalShadowConflicts())
            .Where(conflict => conflict.CommandIds.Count(IsFirm) > 1)];

    bool IsFirm(string commandId) =>
        !defaults.Exists(binding => binding.CommandId == commandId && binding.IsFallback);

    /// <inheritdoc />
    public IReadOnlyList<string> ConflictsFor(string commandId, KeyStroke stroke, KeyStroke? second = null)
    {
        if (stroke.IsNone)
        {
            return [];
        }

        var display = new KeyBinding(commandId, stroke, second).Display;
        var context = defaults.Find(binding => binding.CommandId == commandId)?.Context
                      ?? ShortcutContexts.Global;

        return [.. Entries
            .Where(entry => entry.CommandId != commandId && entry.Display == display)
            .Where(entry => Overlaps(entry.Context, context))
            .Select(entry => entry.CommandId)];
    }

    /// <summary>
    /// Feeds one frame's key state in and returns the command a completed sequence invokes. A chord's
    /// first stroke arms the sequence and returns null; the next stroke either completes it or, if it
    /// matches nothing, cancels it.
    /// </summary>
    /// <param name="input">This frame's input.</param>
    /// <param name="activePanelId">The focused panel, which panel-scoped bindings are matched against.</param>
    /// <returns>The command to run, or null when nothing fired.</returns>
    public string? Dispatch(IInputHandler input, string activePanelId)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (KeyboardUnavailable || KeyStroke.Read(input) is not { } stroke)
        {
            return null;
        }

        if (!pending.IsNone)
        {
            var armed = pending;
            pending = KeyStroke.None;

            if (Best(entry => entry.Effective is { Second: { } second }
                              && entry.Effective.Stroke == armed && second == stroke, activePanelId) is { } chord)
            {
                return chord.CommandId;
            }
        }

        if (Best(entry => !entry.Default.IsContinuous
                          && entry.Effective is { Second: not null } && entry.Effective.Stroke == stroke,
                activePanelId) is not null)
        {
            pending = stroke;
            return null;
        }

        return PressedCommand(stroke, activePanelId);
    }

    string? deferred;

    /// <summary>
    /// Reads this frame's key press for the workbench. A focused text field swallows keys, except a binding that works
    /// in text input: that one is held back so the field can commit its pending edit, then runs on the next frame.
    /// </summary>
    /// <param name="input">This frame's input.</param>
    /// <param name="activePanelId">The focused panel, which panel-scoped bindings are matched against.</param>
    /// <param name="textInputFocused">Whether a text field has focus.</param>
    /// <param name="commitFirst">True when the focused field must release focus before the command runs.</param>
    /// <param name="rawInput">Whether the focused control takes every key.</param>
    /// <returns>The command to run now, or null when nothing fired.</returns>
    public string? DispatchFrame(IInputHandler input, string activePanelId, bool textInputFocused,
        out bool commitFirst, bool rawInput = false)
    {
        ArgumentNullException.ThrowIfNull(input);

        commitFirst = false;
        if (deferred is { } ready)
        {
            deferred = null;
            return ready;
        }

        if (!textInputFocused)
        {
            return Dispatch(input, activePanelId);
        }

        if (KeyStroke.Read(input) is not { } stroke)
        {
            return null;
        }

        var matched = Best(entry => entry.Effective is { Second: null } && entry.Effective.Stroke == stroke
                                    && !entry.Default.IsContinuous
                                    && (rawInput ? entry.Default.WorksInRawInput : entry.Default.WorksInTextInput),
            activePanelId)?.CommandId;

        // A raw input control has no edit to commit, so its command runs at once and it keeps the keyboard.
        if (rawInput)
        {
            return matched;
        }

        deferred = matched;
        commitFirst = deferred is not null;
        return null;
    }

    string? PressedCommand(KeyStroke stroke, string activePanelId)
    {
        var matched = Best(entry => entry.Effective is { Second: null } && entry.Effective.Stroke == stroke, activePanelId);
        return matched?.Default.IsContinuous == true ? null : matched?.CommandId;
    }

    /// <summary>Drops an armed chord, which is what Escape and a focus change do.</summary>
    public void CancelPending() => pending = KeyStroke.None;

    /// <summary>
    /// The matching binding, preferring one scoped to the focused panel over a global one, so a panel
    /// may take a sequence the studio also uses.
    /// </summary>
    ShortcutEntry? Best(Func<ShortcutEntry, bool> matches, string activePanelId)
    {
        var candidates = Entries.Where(matches)
            .Where(entry => ShortcutContexts.IsGlobal(entry.Context) || entry.Context == activePanelId)
            .ToList();

        var scoped = candidates.Where(static entry => !ShortcutContexts.IsGlobal(entry.Context)).ToList();
        return Choose(scoped.Count > 0 ? scoped : candidates);
    }

    /// <summary>A binding that does not give way, if its command can run; else a fallback that can; else the first.</summary>
    ShortcutEntry? Choose(List<ShortcutEntry> candidates)
    {
        var firm = candidates.Where(static entry => !entry.Default.IsFallback).ToList();
        if (firm.Count == candidates.Count)
        {
            return firm.FirstOrDefault();
        }

        return firm.Find(CanRun) ?? candidates.Find(entry => entry.Default.IsFallback && CanRun(entry))
               ?? firm.FirstOrDefault() ?? candidates.FirstOrDefault();
    }

    bool CanRun(ShortcutEntry entry)
    {
        try
        {
            return CanExecute?.Invoke(entry.CommandId) ?? true;
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Shortcuts: the guard of {CommandId} threw", entry.CommandId);
            return false;
        }
    }

    /// <summary>
    /// The binding in force for a declared one, or null when the user cleared it. A rebinding replaces every declared
    /// stroke of the command, so only its first one carries the override.
    /// </summary>
    KeyBinding? Effective(KeyBinding declared)
    {
        if (!overrides.Bindings.TryGetValue(declared.CommandId, out var stored))
        {
            return declared.Stroke.IsNone ? null : declared;
        }

        var primary = defaults.Find(b => b.CommandId == declared.CommandId && b.Context == declared.Context);
        if (stored.Length == 0 || !ReferenceEquals(primary, declared))
        {
            return null;
        }

        if (!KeyBinding.TryParseSequence(stored, out var strokes))
        {
            log.LogWarning("Shortcuts: {Sequence} bound to {CommandId} is not a key sequence", stored,
                declared.CommandId);
            return declared;
        }

        return declared with { Stroke = strokes.First, Second = strokes.Second };
    }

    /// <summary>A global binding also clashes with a panel-scoped one, because it fires inside that panel.</summary>
    IEnumerable<ShortcutConflict> GlobalShadowConflicts()
    {
        var bound = Entries.Where(entry => entry.Effective is not null).ToList();

        return bound.Where(entry => !ShortcutContexts.IsGlobal(entry.Context))
            .Select(scoped => new ShortcutConflict(scoped.Display, scoped.Context,
                [scoped.CommandId, .. bound
                    .Where(other => ShortcutContexts.IsGlobal(other.Context) && other.Display == scoped.Display)
                    .Select(other => other.CommandId)]));
    }

    static bool Overlaps(string left, string right) =>
        left == right || ShortcutContexts.IsGlobal(left) || ShortcutContexts.IsGlobal(right);

    void Persist()
    {
        settings?.NotifyChanged(PageId);
        Changed?.Invoke();
    }
}
