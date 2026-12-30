using System.Globalization;
using Guinevere;

namespace Turian.BuildInsights.Studio;

public sealed partial class BuildInsightsPanel
{
    const int largestCount = 10;

    void Overview(Gui gui)
    {
        using (gui.Node(-1, -1, "buildInsights/overview").Expand().Direction(Axis.Vertical).Gap(Theme.Gap)
                   .Enter())
        {
            gui.ScrollY();
            Tiles(gui);
            using (gui.Node(id: "buildInsights/columns").ExpandWidth().Direction(Axis.Horizontal)
                       .Gap(Theme.Gap * 4f).Enter())
            {
                TypeBars(gui);
                Largest(gui);
            }

            if (manifest!.Packages.Count > 1)
            {
                PackageBars(gui);
            }
        }
    }

    void Tiles(Gui gui)
    {
        var savable = issues.Sum(static issue => issue.SavableBytes);
        using (gui.Node(-1, Theme.RowHeight * 3f, "buildInsights/tiles").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).Enter())
        {
            Tile(gui, "disk", Bytes(manifest!.Packages.Sum(static p => p.TotalPackagedBytes)), "Packages on disk");
            if (Tile(gui, "assets", report!.Rows.Count.ToString(CultureInfo.InvariantCulture), "Assets"))
            {
                pending = () => ShowAssets(null);
            }

            Tile(gui, "packages", manifest.Packages.Count.ToString(CultureInfo.InvariantCulture), "Packages");
            if (Tile(gui, "savable", Bytes(savable), "You can save  ›"))
            {
                pending = () => tab = issuesTab;
            }
        }
    }

    static bool Tile(Gui gui, string name, string value, string caption)
    {
        var id = $"buildInsights/tile/{name}";
        using (gui.Node(-1, Theme.RowHeight * 3f, id).ExpandWidth().Direction(Axis.Vertical).Padding(Theme.Padding)
                   .Gap(Theme.Spacing / 2f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(hot && name is "assets" or "savable" ? Theme.Hover : Theme.Chrome, Theme.Radius);
            }

            gui.ClipContent();
            gui.DrawText(value, Theme.FontSizeTitle, Theme.Ink, centerInRect: false);
            gui.DrawText(caption, Theme.FontSizeSmall, Theme.InkDim, centerInRect: false);
            return gui.Pass == Pass.Pass2Render && hot && interactable.OnClick();
        }
    }

    void TypeBars(Gui gui)
    {
        using (gui.Node(id: "buildInsights/types").ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Spacing / 2f).Enter())
        {
            Heading(gui, "buildInsights/types/title", "Size by type");
            var types = report!.Rows.GroupBy(static r => r.Type)
                .Select(static g => (Type: g.Key, Bytes: g.Sum(static r => r.Stored)))
                .OrderByDescending(static t => t.Bytes).ToArray();
            foreach (var (type, bytes) in types)
            {
                if (Bar(gui, $"buildInsights/type/{type}", type, bytes, types[0].Bytes))
                {
                    pending = () => ShowAssets(type);
                }
            }
        }
    }

    void PackageBars(Gui gui)
    {
        using (gui.Node(id: "buildInsights/packages-bars").ExpandWidth().Direction(Axis.Vertical)
                   .Gap(Theme.Spacing / 2f).Enter())
        {
            Heading(gui, "buildInsights/packages-bars/title", "Packages");
            var max = manifest!.Packages.Max(static p => p.TotalPackagedBytes);
            foreach (var package in manifest.Packages.OrderByDescending(static p => p.TotalPackagedBytes))
            {
                Bar(gui, $"buildInsights/package-bar/{package.PackageId}", $"{package.PackageId}.oap",
                    package.TotalPackagedBytes, max);
            }
        }
    }

    static bool Bar(Gui gui, string id, string label, long value, long max) => Row(gui, id, () =>
    {
        Text(gui, $"{id}/label", label, Theme.Ink, width: Theme.LabelWidth);
        using (gui.Node(-1, Theme.RowHeight, $"{id}/bar").ExpandWidth().Enter())
        {
            if (gui.Pass == Pass.Pass2Render && max > 0)
            {
                var area = gui.CurrentNode.Rect;
                gui.DrawRect(new Rect(area.X, area.Y + Theme.Gap,
                    Math.Max(2f, area.W * value / max), area.H - (Theme.Gap * 2f)), Theme.Accent);
            }
        }

        Text(gui, $"{id}/size", Bytes(value), Theme.InkDim, width: Theme.LabelWidth, right: true);
    });

    void Largest(Gui gui)
    {
        using (gui.Node(id: "buildInsights/largest").ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Spacing / 2f)
                   .Enter())
        {
            Heading(gui, "buildInsights/largest/title", "Largest assets");
            foreach (var asset in report!.Rows.Take(largestCount))
            {
                var id = $"buildInsights/large/{asset.Key:D}";
                if (Row(gui, id, () =>
                    {
                        FileName(gui, $"{id}/name", asset.Name, asset.Folder, Theme.Ink);
                        Text(gui, $"{id}/size", Bytes(asset.Stored), Theme.InkDim, width: Theme.LabelWidth, right: true);
                    }))
                {
                    pending = () => ShowAsset(asset.Key);
                }
            }
        }
    }
}
