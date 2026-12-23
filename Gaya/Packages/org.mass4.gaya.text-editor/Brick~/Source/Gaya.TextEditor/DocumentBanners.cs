namespace Gaya.TextEditor;

/// <summary>The strips above an editor that tell what is wrong with its file and offer what to do about it.</summary>
static class DocumentBanners
{
    /// <summary>Draws the strips a document needs, and tells what happened to it since.</summary>
    /// <param name="gui">The GUI.</param>
    /// <param name="open">The document.</param>
    /// <param name="notifications">Tells the user what happened, or null.</param>
    /// <returns>What a click asked for, to run before the next frame; or null.</returns>
    public static Action? Draw(Gui gui, TextWorkspaceDocument open, INotifications? notifications)
    {
        Action? pending = null;
        if (open.Conflict is { } conflict)
        {
            pending = Banner(gui, StatusKind.Warning, conflict, "conflict", "Reload", "Overwrite") switch
            {
                0 => open.Reload,
                1 => () => Overwrite(open, notifications),
                _ => null,
            };
        }

        if (open.ReadOnlyReason is { } reason)
        {
            Banner(gui, StatusKind.Info, reason, "readonly");
        }

        if (gui.Pass == Pass.Pass2Render && open.Notice is { } notice)
        {
            open.DismissNotice();
            notifications?.Show(notice);
        }

        return pending;
    }

    static void Overwrite(TextWorkspaceDocument open, INotifications? notifications)
    {
        if (open.Save(overwrite: true).Error is { } error)
        {
            notifications?.Show(error, StatusKind.Error);
        }
    }

    /// <summary>Draws a status strip with a message and a button for each action.</summary>
    /// <returns>The index of the clicked button, or -1.</returns>
    public static int Banner(Gui gui, StatusKind kind, string text, string id, params string[] actions)
    {
        var theme = ThemeTokens.Current;
        var colors = theme.Status(kind);
        var gap = theme.Scale(theme.Gap);
        var clicked = -1;
        using (gui.Node(Size.Expand(), Size.FitContent(), $"gaya.text.banner/{id}").Direction(Axis.Horizontal)
                   .Gap(gap).Padding(gap, gap / 2f).AlignContentY(0.5f).Enter())
        {
            gui.DrawBackgroundRect(colors.Background, theme.Scale(theme.Radius));
            gui.SetTextColor(colors.Color);
            gui.Label(text).Width(Size.Expand());
            for (var i = 0; i < actions.Length; i++)
            {
                if (gui.Button(actions[i], id: $"gaya.text.banner/{id}/{i}").Clicked)
                {
                    clicked = i;
                }
            }
        }

        return clicked;
    }
}
