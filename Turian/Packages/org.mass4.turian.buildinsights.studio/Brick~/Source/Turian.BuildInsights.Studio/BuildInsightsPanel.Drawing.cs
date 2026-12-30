using System.Globalization;
using Guinevere;
using GuiColor = Guinevere.Color;

namespace Turian.BuildInsights.Studio;

public sealed partial class BuildInsightsPanel
{

    static void Text(Gui gui, string id, string text, GuiColor color, float? size = null, float width = -1f,
        bool right = false)
    {
        var node = gui.Node(width, Theme.RowHeight, id).AlignContentY(0.5f);
        if (width < 0f)
        {
            node.ExpandWidth();
        }

        if (right)
        {
            node.AlignContentX(1f);
        }

        using (node.Enter())
        {
            gui.ClipContent();
            gui.DrawText(text, size ?? Theme.FontSizeSmall, color, centerInRect: false);
        }
    }

    static void Paragraph(Gui gui, string id, string text, GuiColor color)
    {
        using (gui.Node(id: id).ExpandWidth().Enter())
        {
            gui.DrawText(text, Theme.FontSizeSmall, color, wrapWidth: TextLayoutOptions.FillWidth, centerInRect: false);
        }
    }

    // A row that highlights under the pointer and reports a click; the content is drawn inside it.
    static bool Row(Gui gui, string id, Action content, float? height = null)
    {
        using (gui.Node(-1, height ?? Theme.RowHeight, id).ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            if (hot && gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Hover, Theme.RadiusSmall);
            }

            content();
            return gui.Pass == Pass.Pass2Render && hot && interactable.OnClick();
        }
    }

    // A file name with its folder dimmed behind it, filling the free width.
    static void FileName(Gui gui, string id, string name, string folder, GuiColor color)
    {
        using (gui.Node(-1, Theme.RowHeight, id).ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            gui.ClipContent();
            gui.DrawText(name, Theme.FontSizeSmall, color, centerInRect: false);
            if (folder.Length > 0)
            {
                gui.DrawText(folder, Theme.FontSizeSmall, Theme.InkFaint, centerInRect: false);
            }
        }
    }

    static void Heading(Gui gui, string id, string text)
    {
        using (gui.Node(-1, Theme.HeaderHeight, id).ExpandWidth().AlignContentY(1f).Enter())
        {
            gui.DrawText(text, color: Theme.Ink, centerInRect: false);
        }
    }

    static string Bytes(long value) => value switch
    {
        >= 1_048_576 => string.Create(CultureInfo.InvariantCulture, $"{value / 1_048_576d:0.##} MiB"),
        >= 1024 => string.Create(CultureInfo.InvariantCulture, $"{value / 1024d:0.#} KiB"),
        _ => $"{value} B",
    };
}
