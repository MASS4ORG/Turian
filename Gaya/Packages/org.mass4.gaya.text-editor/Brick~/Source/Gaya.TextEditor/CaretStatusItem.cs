using System.Globalization;

namespace Gaya.TextEditor;

/// <summary>
/// The status bar's facts about the active text file: caret position, language, line break, encoding and indentation.
/// A click on the position asks for a line to go to; one on the last three opens a menu that changes them for the file.
/// </summary>
/// <param name="active">The active text document, or null.</param>
public sealed class CaretStatusItem(Func<TextWorkspaceDocument?> active) : IChromeItem
{
    const string Id = "statusbar/caret";
    const string Position = "Go to line";
    const string Language = "Language";
    internal const string LineBreak = "Line break";
    internal const string EncodingPart = "Encoding";
    internal const string IndentationPart = "Indentation";

    TextWorkspaceDocument? document;
    IReadOnlyList<(string Text, string Tip)> parts = [];
    string? menu;
    Vector2 menuPosition;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            document = active();
            parts = document is null ? [] : Describe(document);
        }

        if (document is not { } open || parts.Count == 0)
        {
            menu = null;
            return;
        }

        var theme = ThemeTokens.Current;
        using (gui.Node(-1, -1, Id).ExpandHeight().Direction(Axis.Horizontal).Padding(theme.Scale(4f), 0f).Enter())
        {
            foreach (var (text, tip) in parts)
            {
                if (!Part(gui, text, tip, out var corner))
                {
                    continue;
                }

                gui.RequestFrame();
                if (tip == Position)
                {
                    open.GoToLineRequested = true;
                }
                else
                {
                    (menu, menuPosition) = (tip, corner);
                }
            }
        }

        var isOpen = menu is not null;
        gui.ContextMenu(ref isOpen, builder => BuildMenu(builder, open, menu), menuPosition, id: Id + "/menu");
        menu = isOpen ? menu : null;
    }

    /// <summary>The choices of one part.</summary>
    internal static void BuildMenu(ContextMenuBuilder menu, TextWorkspaceDocument document, string? part)
    {
        switch (part)
        {
            case LineBreak:
                foreach (var (name, value) in new[] { ("LF", "\n"), ("CRLF", "\r\n") })
                {
                    menu.Item(Choice(name, document.State.Document.LineBreak == value),
                        () => document.SetLineBreak(value), document.CanChangeLineBreak);
                }

                break;
            case EncodingPart:
                foreach (var format in TextFile.Formats)
                {
                    menu.Item(Choice(format.Name, document.EncodingName == format.Name),
                        () => document.SetEncoding(format), document.CanChangeEncoding);
                }

                break;
            case IndentationPart:
                IndentationMenu(menu, document);
                break;
        }
    }

    static void IndentationMenu(ContextMenuBuilder menu, TextWorkspaceDocument document)
    {
        var (spaces, size) = (document.State.Settings.InsertSpaces, document.State.Settings.TabSize);
        menu.Item(Choice("Spaces", spaces), () => document.SetIndentation(true, size))
            .Item(Choice("Tabs", !spaces), () => document.SetIndentation(false, size))
            .Separator();
        foreach (var width in new[] { 2, 4, 8 })
        {
            menu.Item(Choice(string.Create(CultureInfo.InvariantCulture, $"Size {width}"), size == width),
                () => document.SetIndentation(spaces, width));
        }

        menu.Separator().Item(Choice("Convert Existing Lines", false), document.ConvertIndentation, !document.IsReadOnly);
    }

    static Content Choice(string label, bool chosen) => (chosen ? "✓  " : "     ") + label;

    /// <summary>The parts, left to right; the language is left out when it is not known.</summary>
    internal static IReadOnlyList<(string Text, string Tip)> Describe(TextWorkspaceDocument document)
    {
        var buffer = document.State.Document.Buffer;
        var caret = document.State.Document.Primary.Caret;
        var line = buffer.LineOf(caret);
        var column = caret - buffer.LineStart(line);
        var settings = document.State.Settings;
        List<(string, string)> parts =
        [
            (string.Create(CultureInfo.InvariantCulture, $"{line + 1}:{column + 1}"), Position),
        ];
        if (TextLanguages.NameOf(document.LanguageId) is { } language)
        {
            parts.Add((language, Language));
        }

        parts.Add((document.State.Document.LineBreak switch { "\r\n" => "CRLF", "\r" => "CR", _ => "LF" }, LineBreak));
        parts.Add((document.EncodingName, EncodingPart));
        parts.Add((string.Create(CultureInfo.InvariantCulture,
            $"{(settings.InsertSpaces ? "Spaces" : "Tab")} {settings.TabSize}"), IndentationPart));
        return parts;
    }

    static bool Part(Gui gui, string text, string tip, out Vector2 corner)
    {
        var theme = ThemeTokens.Current;
        var id = $"{Id}/{tip}";
        using (gui.Node(-1, -1, id).ExpandHeight().Padding(theme.Scale(6f), 0f).AlignContentY(0.5f).Enter())
        {
            corner = gui.CurrentNode.Rect.Position;
            var interactable = gui.GetInteractable();
            var hot = tip != Language && interactable.OnHover();
            if (hot && gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(theme.Hover, 3f);
            }

            gui.DrawText(text, theme.Text(12), hot ? theme.Ink : theme.InkDim);
            gui.Tooltip(gui.CurrentNode, tip, id: id + "/tip");
            return tip != Language && gui.Pass == Pass.Pass2Render
                && (interactable.OnClick() || interactable.OnClick(MouseButton.Right));
        }
    }
}
