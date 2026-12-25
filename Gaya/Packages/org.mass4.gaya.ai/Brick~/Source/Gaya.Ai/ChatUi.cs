namespace Gaya.Ai;

/// <summary>Controls the chat draws the same way everywhere.</summary>
static class ChatUi
{
    static ThemeTokens Theme => ThemeTokens.Current;

    public static float BodySize => Theme.Text(Theme.FontSize);

    public static float SmallSize => Theme.Text(Theme.FontSizeSmall);

    /// <summary>A button with only an icon, told by its tooltip.</summary>
    public static bool IconButton(Gui gui, string icon, string label, string id, bool enabled = true,
        Color? color = null)
    {
        gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
        var glyph = gui.ResolveIcon(icon);
        var shown = color is { } tint && glyph is not null ? glyph with { Color = tint } : glyph;
        var button = gui.Button(((Content)shown).Labeled(label), enabled, id: id);
        gui.Tooltip(button, label, id: id + "/tip");
        return button.Clicked;
    }

    /// <summary>The padding of a text field as low as a toolbar, which keeps its text in the middle.</summary>
    public static LayoutNode Low(LayoutNode field) => field.Padding(Theme.Scale(6f), Theme.Scale(3f));

    /// <summary>A text button at the height of the toolbar.</summary>
    public static bool Button(Gui gui, Content content, string id, bool enabled = true, bool primary = false)
    {
        gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
        return gui.Button(content, enabled, classes: primary ? ["primary"] : null, id: id).Clicked;
    }

    /// <summary>
    /// A text button whose label is cut with an ellipsis where the button would be wider than <c>width</c>. The tooltip
    /// has the whole label then, and what <c>tip</c> says.
    /// </summary>
    public static bool FittedButton(Gui gui, string label, string id, float? width, string icon, string tip)
    {
        gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
        var shown = width is { } wide ? Fit(gui, label, wide - ButtonPadding - Theme.Scale(20f)) : label;
        var button = gui.Button(Content.Row(gui.ResolveIcon(icon), shown), id: id);
        gui.Tooltip(button, shown == label ? tip : $"{label}\n{tip}", maxWidth: Theme.Scale(360f), id: id + "/tip");
        return button.Clicked;
    }

    /// <summary>The width a button needs beside its label.</summary>
    public static float ButtonPadding => Theme.Scale(32f);

    /// <summary>The text, cut with an ellipsis where it is wider than <c>width</c>.</summary>
    public static string Fit(Gui gui, string text, float width)
    {
        if (gui.MeasureTextWidth(text) <= width)
        {
            return text;
        }

        var length = text.Length - 1;
        while (length > 0 && (char.IsHighSurrogate(text[length - 1])
                   || gui.MeasureTextWidth(text[..length] + "…") > width))
        {
            length--;
        }

        return text[..length].TrimEnd() + "…";
    }

    /// <summary>A theme icon at text size.</summary>
    public static void Icon(Gui gui, string icon, Color color, float size = 13f)
    {
        var glyph = gui.ResolveIcon(icon);
        gui.Icon(glyph, Theme.Scale(size), color);
    }

    /// <summary>The logo of an agent in a box as tall as the row, told by its tooltip.</summary>
    public static void Logo(Gui gui, IAgentProvider? provider, string id, float size = 15f)
    {
        using (gui.Node(Theme.Scale(size + 2f), Theme.Scale(size + 2f), id).AlignContent(0.5f, 0.5f).Enter())
        {
            var glyph = gui.ResolveIcon(provider?.Icon ?? Icons.Chat);
            gui.Icon(glyph, Theme.Scale(size), glyph?.Color ?? Theme.Ink);
            if (provider is not null)
            {
                gui.Tooltip(gui.CurrentNode, provider.Name, id: id + "/tip");
            }
        }
    }

    /// <summary>Whether the current node was pressed; its hover tints it.</summary>
    public static bool Clicked(Gui gui, MouseButton button = MouseButton.Left, bool tint = true)
    {
        var interactable = gui.GetInteractable();
        var hot = interactable.OnHover();
        if (gui.Pass != Pass.Pass2Render)
        {
            return false;
        }

        if (hot && tint)
        {
            gui.DrawBackgroundRect(Theme.Hover, Theme.Scale(Theme.Radius));
        }

        return hot && interactable.OnClick(button);
    }

    /// <summary>A line of dim text that wraps.</summary>
    public static void Note(Gui gui, string text, Color? color = null) => gui.DrawText(text, SmallSize,
        color ?? Theme.InkDim, wrapWidth: TextLayoutOptions.FillWidth, centerInRect: false);

    /// <summary>A line of body text that wraps and can be selected.</summary>
    public static void Selectable(Gui gui, string text, Color? color = null, Font? font = null, float size = 0) =>
        gui.DrawText(text, true, size > 0 ? size : BodySize, color ?? Theme.Ink, font,
            TextLayoutOptions.FillWidth, centerInRect: false);

    /// <summary>A file or folder name without its path.</summary>
    public static string NameOf(string path) => path.Length == 0 ? path : WorkspacePaths.TitleOf(path);
}
