using Guinevere;
using Turian.Editor.Core;
using Turian.Engine.Core;

namespace Turian.BuildInsights.Studio;

public sealed partial class BuildInsightsPanel
{
    const int linkLimit = 50;
    const string automatic = "Automatic";

    void Details(Gui gui)
    {
        using (gui.Node(-1, -1, "buildInsights/inspector").Expand().Direction(Axis.Vertical).Gap(Theme.Spacing / 2f)
                   .Padding(Theme.Padding, 0f).Enter())
        {
            if (selected is not { } key || report!.Find(key) is not { } asset)
            {
                Paragraph(gui, "buildInsights/hint",
                    "Select an asset to see why it ships, what uses it and what it uses.", Theme.InkDim);
                return;
            }

            gui.ScrollY();
            Title(gui, asset);
            Facts(gui, asset);
            Actions(gui, asset);
            Why(gui, key);
            Links(gui, "used-by", "Used by", report.UsedBy(key));
            Links(gui, "uses", "Uses", report.Uses(key));
            if (report.Broken(key) is var broken and > 0)
            {
                Paragraph(gui, "buildInsights/broken", broken == 1
                    ? "1 thing it uses no longer exists."
                    : $"{broken} things it uses no longer exist.", Theme.Error);
            }
        }
    }

    void Title(Gui gui, AssetRow asset)
    {
        using (gui.Node(-1, Theme.MenuHeight, "buildInsights/title").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            var button = gui.Button("‹ Back", enabled: back.Count > 0, id: "buildInsights/back");
            gui.Tooltip(button, "Back to the previous asset (Alt+Left)");
            if (button.Clicked)
            {
                pending = GoBack;
            }

            Text(gui, "buildInsights/name", asset.Name, Theme.Ink, Theme.FontSizeLarge);
        }
    }

    void Facts(Gui gui, AssetRow asset)
    {
        if (asset.Folder.Length > 0)
        {
            Paragraph(gui, "buildInsights/folder", asset.Folder, Theme.InkDim);
        }

        var parts = asset.Parts > 0 ? $" · {asset.Parts} imported {(asset.Parts == 1 ? "part" : "parts")}" : "";
        Text(gui, "buildInsights/kind", asset.Type + parts, Theme.InkDim);
        Text(gui, "buildInsights/size", $"{Bytes(asset.Stored)} stored · {Bytes(asset.Raw)} original", Theme.InkDim);
        Text(gui, "buildInsights/in", $"In {string.Join(", ", asset.Packages.Select(static p => p + ".oap"))}",
            Theme.InkDim);
    }

    void Actions(Gui gui, AssetRow asset)
    {
        var inProject = project is not null && File.Exists(Path.Combine(project, report!.PathOf(asset.Key)));
        var key = asset.Key;
        var leftOut = delivery?.Exclude.Contains(key) == true;
        var removable = editable && (leftOut || CanLeaveOut(key));
        if (!inProject && !editable)
        {
            return;
        }

        using (gui.Node(-1, Theme.MenuHeight, "buildInsights/actions").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            if (inProject && gui.Button("Show in Assets", id: "buildInsights/reveal").Clicked)
            {
                pending = () => revealAsset(key);
            }

            if (removable && gui.Button(leftOut ? "Put back" : "Leave out", id: "buildInsights/leave-out").Clicked)
            {
                pending = () => Edit([key], leftOut ? "Put Asset Back" : "Leave Asset Out", d =>
                {
                    if (leftOut)
                    {
                        d.MakeAutomatic([key]);
                    }
                    else
                    {
                        d.LeaveOut([key]);
                    }
                });
            }
        }

        if (editable && !leftOut && delivery is { Packages.Count: > 1 })
        {
            PackageChoice(gui, key, delivery);
        }

        if (leftOut || edited.Contains(key))
        {
            Text(gui, "buildInsights/applies",
                leftOut ? "Left out of the next build." : "Applies to the next build.", Theme.Success);
        }
    }

    // Leaving out something the rest of the build needs would only make the next build fail.
    bool CanLeaveOut(Guid key, HashSet<Guid>? together = null) =>
        (report!.ReasonOf(key) is BuildIncludeReason.Untracked or BuildIncludeReason.PackageContents
            || delivery?.AlwaysInclude.Contains(key) == true)
        && report.UsedBy(key).All(user => report.Find(user) is null || together?.Contains(user) == true
            || delivery?.Exclude.Contains(user) == true);

    void PackageChoice(Gui gui, Guid key, BuildDelivery policy)
    {
        string[] names = [automatic, .. policy.Packages.Select(static p => p.Id)];
        var current = policy.Packages.FindIndex(p => p.Roots.Contains(key)) + 1;
        var index = current;
        using (gui.Node(-1, Theme.MenuHeight, "buildInsights/assign-row").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            gui.DrawText("Package", Theme.FontSizeSmall, Theme.InkDim, centerInRect: false);
            Content[] labels = [.. names.Select(static n => (Content)n)];
            gui.Dropdown(labels, ref index, id: "buildInsights/assign").Width(Theme.FieldWidth);
        }

        if (index != current)
        {
            var target = index == 0 ? null : names[index];
            pending = () => Edit([key], "Assign Asset Package", d =>
            {
                if (target is null)
                {
                    d.MakeAutomatic([key]);
                }
                else
                {
                    d.Assign([key], target);
                }
            });
        }
    }

    void Why(Gui gui, Guid key)
    {
        Heading(gui, "buildInsights/why", "Why it's in the build");
        var chain = report!.Why(key);
        var reason = report.ReasonOf(key);
        if (reason == BuildIncludeReason.Untracked)
        {
            Paragraph(gui, "buildInsights/reason", "Nothing refers to it. It ships because unused assets are included.",
                Theme.Warning);
            return;
        }

        if (chain.Count == 1)
        {
            Paragraph(gui, "buildInsights/reason", reason switch
            {
                BuildIncludeReason.PackageContents => "A folder or label rule of its package adds it.",
                BuildIncludeReason.PlatformIncluded => "It is included for this platform.",
                _ => StartingPoint(key) is { } start ? $"It is {start}." : "It is where the build starts from.",
            }, Theme.InkDim);
            return;
        }

        if (chain.Count == 2 && report.PathOf(chain[0]).EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            Paragraph(gui, "buildInsights/reason", $"Used by script {report.NameOf(chain[0])}.", Theme.InkDim);
            return;
        }

        for (var i = 0; i < chain.Count; i++)
        {
            var step = chain[i];
            var last = i == chain.Count - 1;
            var label = last ? "this asset" : report.NameOf(step);
            if (i == 0 && StartingPoint(step) is { } start)
            {
                label = $"{label}  ({start})";
            }

            Link(gui, $"buildInsights/why/{i}", i == 0 ? label : "› " + label, last ? null : step);
        }
    }

    string? StartingPoint(Guid key) => startingPoints.GetValueOrDefault(key);

    // Reads the project's settings files, so it runs when a build loads rather than every frame.
    void ReadStartingPoints()
    {
        startingPoints.Clear();
        if (settings.Settings is not { } current)
        {
            return;
        }

        foreach (var source in ProjectSettingsLoader.EffectiveSources(current.AssetsAbsoluteDir, null))
        {
            startingPoints[source.AssetId] = "a project setting";
        }

        if (current.Get<PlayerSettings>().StartupScene is { IsEmpty: false } startup)
        {
            startingPoints[startup.AssetId] = "the startup scene";
        }
    }

    void Links(Gui gui, string section, string title, IReadOnlyList<Guid> keys)
    {
        Heading(gui, $"buildInsights/{section}", $"{title} ({keys.Count})");
        foreach (var key in keys.OrderBy(report!.NameOf, StringComparer.OrdinalIgnoreCase).Take(linkLimit))
        {
            Link(gui, $"buildInsights/{section}/{key:D}", report.NameOf(key), key);
        }

        if (keys.Count > linkLimit)
        {
            Text(gui, $"buildInsights/{section}/more", $"and {keys.Count - linkLimit} more", Theme.InkDim);
        }
    }

    // Files that do not ship, such as scripts, have no row to go to and are plain text.
    void Link(Gui gui, string id, string label, Guid? target)
    {
        var key = target is { } wanted && report!.Find(wanted) is not null ? target : null;
        if (Row(gui, id, () => Text(gui, $"{id}/text", label, key is null ? Theme.InkDim : Theme.Ink)) && key is { } go)
        {
            pending = () =>
            {
                Select(go);
                scrollToSelection = true;
            };
        }
    }
}
