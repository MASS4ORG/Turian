namespace Gaya.Host;

/// <summary>What the user chose for documents with unsaved edits.</summary>
public enum UnsavedChoice
{
    /// <summary>Write the edits first.</summary>
    Save,

    /// <summary>Drop the edits.</summary>
    Discard,
}

/// <summary>
/// Asks what to do with unsaved edits before a document closes or the application exits: save them, discard them or
/// cancel. Renders in the workbench overlay slot.
/// </summary>
/// <param name="localization">Translates the dialog; null keeps English.</param>
public sealed class UnsavedDocumentsDialog(IShellLocalization? localization = null) : IChromeItem
{
    const float DialogWidth = 440f;
    const float BodyHeight = 72f;
    const float ButtonWidth = 110f;

    static ThemeTokens Theme => ThemeTokens.Current;

    bool isOpen;
    string message = string.Empty;
    Action<UnsavedChoice>? decided;
    Action? cancelled;

    /// <summary>Whether the dialog is waiting for an answer.</summary>
    public bool IsOpen => isOpen;

    /// <summary>
    /// Opens the dialog. <paramref name="onDecided"/> runs when the user saves or discards; cancelling, by the button
    /// or by dismissing the dialog, runs <paramref name="onCancelled"/>.
    /// </summary>
    /// <param name="question">The question shown, already translated.</param>
    /// <param name="onDecided">What to do with the user's choice.</param>
    /// <param name="onCancelled">What to do when the user cancels, or null for nothing.</param>
    public void Ask(string question, Action<UnsavedChoice> onDecided, Action? onCancelled = null)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(onDecided);

        Cancel();
        message = question;
        decided = onDecided;
        cancelled = onCancelled;
        isOpen = true;
    }

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        gui.Dialog(ref isOpen, T(L("Unsaved Changes")), () => Body(gui), () => Footer(gui))
            .Width(Theme.Scale(DialogWidth)).Height(Theme.Scale(BodyHeight) + gui.ControlStyle.FieldHeight * 2.5f + 4f);

        if (!isOpen)
        {
            Cancel();
        }
    }

    /// <summary>Answers a choice as though the user had clicked it.</summary>
    /// <param name="choice">The choice.</param>
    public void Decide(UnsavedChoice choice)
    {
        var callback = decided;
        decided = null;
        cancelled = null;
        isOpen = false;
        callback?.Invoke(choice);
    }

    /// <summary>Dismisses the dialog as though the user had cancelled.</summary>
    public void Dismiss()
    {
        isOpen = false;
        Cancel();
    }

    string T(string source) => localization?.T(source) ?? source;

    void Cancel()
    {
        var callback = cancelled;
        decided = null;
        cancelled = null;
        callback?.Invoke();
    }

    void Body(Gui gui)
    {
        using (gui.Node().Expand().AlignContentY(0.5f).Enter())
        {
            gui.DrawText(message, Theme.Text(13f), Theme.Ink, centerInRect: false);
        }
    }

    void Footer(Gui gui)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(8f)).Enter())
        {
            if (gui.Button(T(L("Save"))).Width(Theme.Scale(ButtonWidth)).Height(Theme.Scale(28f)).Clicked)
            {
                Decide(UnsavedChoice.Save);
            }

            if (gui.Button(T(L("Don't Save"))).Width(Theme.Scale(ButtonWidth)).Height(Theme.Scale(28f)).Clicked)
            {
                Decide(UnsavedChoice.Discard);
            }

            if (gui.Button(T(L("Cancel"))).Width(Theme.Scale(ButtonWidth)).Height(Theme.Scale(28f)).Clicked)
            {
                isOpen = false;
            }
        }
    }
}
