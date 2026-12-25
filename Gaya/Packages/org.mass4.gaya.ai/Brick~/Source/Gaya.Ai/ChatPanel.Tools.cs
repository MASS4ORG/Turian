using System.Runtime.CompilerServices;

namespace Gaya.Ai;

/// <summary>A tool call: one line that unfolds into its files, changes and output.</summary>
public sealed partial class ChatPanel
{
    const int MaxDiffRows = 200;
    const int MaxOutputRows = 14;

    sealed class OutputView
    {
        public readonly ConsoleView View = new();
        public ConsoleLine[] Lines = [];
    }

    readonly ConditionalWeakTable<ToolCall, OutputView> outputs = [];
    readonly ConditionalWeakTable<FileEdit, IReadOnlyList<DiffLine>> diffs = [];

    static string IconOf(ToolKind kind) => kind switch
    {
        ToolKind.Read => Icons.AssetText,
        ToolKind.Edit => Icons.GitModified,
        ToolKind.Search => Icons.Search,
        ToolKind.Execute => Icons.Terminal,
        ToolKind.Fetch => Icons.External,
        ToolKind.Delegate => Icons.Chat,
        _ => Icons.Options,
    };

    void Tool(Gui gui, ToolEntry tool, string id)
    {
        var call = tool.Call;
        var (state, color) = call.Status switch
        {
            ToolStatus.Running => (T(L("running")), Theme.Info),
            ToolStatus.Failed => (T(L("failed")), Theme.Error),
            _ => (string.Empty, Theme.InkDim),
        };
        var root = model.Folder + Path.DirectorySeparatorChar;
        var title = ChatText.FirstLine(call.Title.Replace(root, string.Empty), 200);
        Fold(gui, tool, id, IconOf(call.Kind), Theme.InkDim, title, state, color);
        if (expanded.Contains(tool))
        {
            ToolDetails(gui, call, id);
        }
    }

    void ToolDetails(Gui gui, ToolCall call, string id)
    {
        if (call.Title.Contains('\n') || call.Title.Length > 60)
        {
            ChatUi.Selectable(gui, call.Title, Theme.InkDim, gui.Fonts.ResolveRole(FontRole.Code), ChatUi.SmallSize);
        }

        for (var i = 0; i < call.Files.Count; i++)
        {
            if (call.Edits.All(edit => edit.Path != call.Files[i]))
            {
                FileLine(gui, call.Files[i], $"{id}/path{i}");
            }
        }

        for (var i = 0; i < call.Edits.Count; i++)
        {
            Edit(gui, call.Edits[i], $"{id}/edit{i}");
        }

        if (call.Output.Length > 0)
        {
            Output(gui, call, id);
        }
    }

    void FileLine(Gui gui, string path, string id)
    {
        using (gui.Node(-1, Theme.Scale(22f), id).ExpandWidth().Direction(Axis.Horizontal).Gap(Theme.Scale(6f))
                   .AlignContentY(0.5f).Enter())
        {
            using (gui.Node().ExpandWidth().ExpandHeight().AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                gui.DrawText(Relative(path), ChatUi.SmallSize, Theme.InkDim, centerInRect: false);
            }

            if (ChatUi.IconButton(gui, Icons.External, T(L("Open file")), id + "/open"))
            {
                OpenLink(path);
            }
        }
    }

    string Relative(string path)
    {
        var relative = Path.GetRelativePath(model.Folder, path);
        return relative.StartsWith("..", StringComparison.Ordinal) ? path : relative;
    }

    /// <summary>A file change, with added and removed lines colored.</summary>
    void Edit(Gui gui, FileEdit edit, string id)
    {
        FileLine(gui, edit.Path, id + "/file");
        var lines = diffs.GetValue(edit, static e => LineDiff.Compute(e.OldText, e.NewText));
        var font = gui.Fonts.ResolveRole(FontRole.Code);
        var height = ChatUi.SmallSize * 1.4f;
        using (gui.Node(-1, -1, id + "/diff").ExpandWidth().Direction(Axis.Vertical).Enter())
        {
            gui.ClipContent();
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Field, Theme.Scale(Theme.RadiusSmall));
            }

            foreach (var line in lines.Take(MaxDiffRows))
            {
                DiffRow(gui, line, font, height);
            }

            if (lines.Count > MaxDiffRows)
            {
                ChatUi.Note(gui, string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    T(L("… {0} more lines")), lines.Count - MaxDiffRows));
            }
        }
    }

    // Wrapped, never cut off: this is also what the user approves.
    static void DiffRow(Gui gui, DiffLine line, Font? font, float height)
    {
        var (mark, kind) = line.Kind switch
        {
            DiffKind.Added => ("+ ", StatusKind.Created),
            DiffKind.Removed => ("- ", StatusKind.Deleted),
            _ => ("  ", (StatusKind?)null),
        };
        using (gui.Node(-1, -1).ExpandWidth().MinHeight(height).Padding(Theme.Scale(6f), 0)
                   .TextWrap(TextWrapMode.WordThenCharacter).AlignContentY(0.5f).Enter())
        {
            if (kind is { } tint && gui.Pass == Pass.Pass2Render)
            {
                var color = Theme.Status(tint).Color;
                gui.DrawRect(gui.CurrentNode.Rect, Color.FromArgb(40, color.R, color.G, color.B));
            }

            ChatUi.Selectable(gui, mark + line.Text,
                kind is { } ink ? Theme.Status(ink).Color : Theme.InkDim, font, ChatUi.SmallSize);
        }
    }

    void Output(Gui gui, ToolCall call, string id)
    {
        var output = outputs.GetValue(call, ParseOutput);
        var size = ChatUi.SmallSize;
        var height = Math.Min(output.Lines.Length, MaxOutputRows) * size * 1.5f + Theme.Scale(8f);
        using (gui.Node(-1, height, id + "/output").ExpandWidth().Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRect(gui.CurrentNode.Rect, Theme.Field, Theme.Scale(Theme.RadiusSmall));
            }

            output.View.Translate = T;
            if (output.View.Render(gui, id + "/console", output.Lines, size) is { } link)
            {
                Open(link);
            }
        }
    }

    OutputView ParseOutput(ToolCall call)
    {
        var parser = new AnsiParser();
        var folder = model.Folder;
        return new OutputView
        {
            Lines =
            [
                .. call.Output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Select(raw =>
                {
                    var (text, spans) = parser.Parse(raw);
                    return new ConsoleLine(text, spans, ConsoleLinks.Find(text, folder));
                }),
            ],
        };
    }
}
