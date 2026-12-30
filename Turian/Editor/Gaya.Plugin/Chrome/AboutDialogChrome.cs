namespace Gaya.Plugin.Turian;

/// <summary>
/// Hosts the Help &gt; About dialog: the application's logo, name, build version and compilation date, links
/// to documentation and community spaces, and the contributor list from <c>docs/CONTRIBUTORS.md</c>.
/// Renders in the workbench overlay slot when opened through the Help menu.
/// </summary>
sealed class AboutDialogChrome(StudioLocalization localization) : IChromeItem
{
    const float dialogWidth = 360f;


    static readonly Lazy<SKImage?> Logo = new(LoadLogo);

    static ThemeTokens Theme => ThemeTokens.Current;

    bool isOpen;

    /// <summary>Opens the dialog. Called from the Help &gt; About command.</summary>
    public void Open() => isOpen = true;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        gui.Dialog(ref isOpen, localization.T("About Gaya"), () => Body(gui), () => Footer(gui))
            .Width(Theme.DialogWidth).Height(Theme.ListHeight + Theme.RowHeight * 5f + gui.ControlStyle.FieldHeight * 2.5f + 4f);
    }

    void Body(Gui gui)
    {
        using (gui.Node(Theme.DialogWidth - Theme.Gap * 5f, Theme.ListHeight + Theme.RowHeight * 4f, "about/scroll")
                   .Direction(Axis.Vertical).AlignContentX(0.5f).Gap(Theme.Gap * 2f).Enter())
        {
            gui.ScrollY(Theme.InkDim, Theme.Chrome);
            Header(gui);
            Links(gui);
            Contributors(gui);
        }
    }

    void Header(Gui gui)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).AlignContentX(0.5f)
                   .Gap(Theme.Spacing).Enter())
        {
            if (Logo.Value is { } image)
            {
                gui.Image(image, Theme.LabelWidth, Theme.LabelWidth);
            }
            else
            {
                gui.DrawText("◉", Theme.FontSizeDisplay * 3f, Theme.Accent);
            }

            gui.DrawText("Gaya", Theme.FontSizeDisplay, Theme.Ink);
            gui.DrawText(localization.T("Version {0}", BuildInfo.Version), color: Theme.InkDim);
            gui.DrawText(localization.T("Built {0}", BuildInfo.CompilationDate), Theme.FontSizeSmall, Theme.InkDim);
        }
    }

    void Links(Gui gui)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Gap).Enter())
        {
            Divider(gui);
            gui.DrawText(localization.T("Documentation & Community"), Theme.FontSizeSubtitle, Theme.Ink, centerInRect: false);

            Link(gui, L("Documentation"), "https://Turian.MASS4.org/");
            Link(gui, L("Blog"), "https://Turian.MASS4.org/blog");
            Link(gui, L("Changelog"), "https://github.com/MASS4ORG/Turian/blob/main/docs/CHANGELOG.md");
            Link(gui, L("Discord"), "https://discord.com/channels/1104509879269457982/1104509879865057342");
            Link(gui, L("Matrix"), "https://matrix.to/#/!yyiCIgJgQDezXOaEgK:matrix.org?via=matrix.org");
            Link(gui, L("Issues"), "https://github.com/MASS4ORG/Turian/issues");
        }
    }

    void Contributors(Gui gui)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Spacing).Enter())
        {
            Divider(gui);
            gui.DrawText(localization.T("Contributors"), Theme.FontSizeSubtitle, Theme.Ink, centerInRect: false);

            foreach (var line in BuildInfo.Contributors.Split('\n'))
            {
                if (line.Length == 0)
                {
                    continue;
                }

                gui.DrawText(line, color: Theme.InkDim, centerInRect: false);
            }
        }
    }

    static void Divider(Gui gui)
    {
        using (gui.Node(Theme.DialogWidth - Theme.Gap * 5f, Theme.BorderWidth).Enter())
        {
            gui.DrawBackgroundRect(Theme.Border);
        }
    }

    void Link(Gui gui, string label, string url)
    {
        if (gui.Button(localization.T(label)).Width(Theme.DialogWidth - Theme.Gap * 5f).Height(Theme.MenuHeight).Clicked)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
    }

    void Footer(Gui gui)
    {
        if (gui.Button(localization.T("Close")).Width(Theme.LabelWidth).Height(Theme.MenuHeight).Clicked)
        {
            isOpen = false;
        }
    }

    /// <summary>Loads the embedded logo once; falls back to a glyph when the resource is missing.</summary>
    static SKImage? LoadLogo()
    {
        using var stream = typeof(AboutDialogChrome).Assembly
            .GetManifestResourceStream("Gaya.Plugin.Turian.Resources.logo.png");
        return stream is null ? null : SKImage.FromEncodedData(stream);
    }
}
