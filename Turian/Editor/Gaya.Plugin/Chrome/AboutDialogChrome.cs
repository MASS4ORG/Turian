namespace Gaya.Plugin.Turian;

/// <summary>
/// Hosts the Help &gt; About dialog: the studio's logo, name, build version and compilation date, links
/// to documentation and community spaces, and the contributor list from <c>docs/CONTRIBUTORS.md</c>.
/// Renders in the workbench overlay slot when opened through the Help menu.
/// </summary>
sealed class AboutDialogChrome(StudioLocalization localization) : IChromeItem
{
    const float dialogWidth = 360f;
    const float bodyHeight = 420f;
    const float logoSize = 96f;

    /// <summary>The dialog body's own padding (16 either side) subtracted from <see cref="dialogWidth"/>.</summary>
    const float contentWidth = dialogWidth - 32f;

    static readonly Lazy<SKImage?> Logo = new(LoadLogo);

    static ThemeTokens Theme => ThemeTokens.Current;

    bool isOpen;

    /// <summary>Opens the dialog. Called from the Help &gt; About command.</summary>
    public void Open() => isOpen = true;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        gui.Dialog(ref isOpen, localization.T("About Turian Studio"), () => Body(gui), () => Footer(gui))
            .Width(Theme.Scale(dialogWidth)).Height(Theme.Scale(bodyHeight) + gui.ControlStyle.FieldHeight * 2.5f + 4f);
    }

    void Body(Gui gui)
    {
        using (gui.Node(Theme.Scale(contentWidth), Theme.Scale(bodyHeight - 32f), "about/scroll")
                   .Direction(Axis.Vertical).AlignContentX(0.5f).Gap(Theme.Scale(12f)).Enter())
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
                   .Gap(Theme.Scale(4f)).Enter())
        {
            if (Logo.Value is { } image)
            {
                gui.Image(image, Theme.Scale(logoSize), Theme.Scale(logoSize));
            }
            else
            {
                gui.DrawText("◉", Theme.Text(52f), Theme.Accent);
            }

            gui.DrawText("Turian Studio", Theme.Text(18f), Theme.Ink);
            gui.DrawText(localization.T("Version {0}", BuildInfo.Version), Theme.Text(12f), Theme.InkDim);
            gui.DrawText(localization.T("Built {0}", BuildInfo.CompilationDate), Theme.Text(11f), Theme.InkDim);
        }
    }

    void Links(Gui gui)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(8f)).Enter())
        {
            Divider(gui);
            gui.DrawText(localization.T("Documentation & Community"), Theme.Text(14f), Theme.Ink, centerInRect: false);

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
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(4f)).Enter())
        {
            Divider(gui);
            gui.DrawText(localization.T("Contributors"), Theme.Text(14f), Theme.Ink, centerInRect: false);

            foreach (var line in BuildInfo.Contributors.Split('\n'))
            {
                if (line.Length == 0)
                {
                    continue;
                }

                gui.DrawText(line, Theme.Text(12f), Theme.InkDim, centerInRect: false);
            }
        }
    }

    static void Divider(Gui gui)
    {
        using (gui.Node(Theme.Scale(contentWidth), Theme.Scale(1f)).Enter())
        {
            gui.DrawBackgroundRect(Theme.Border);
        }
    }

    void Link(Gui gui, string label, string url)
    {
        if (gui.Button(localization.T(label)).Width(Theme.Scale(contentWidth)).Height(Theme.Scale(28f)).Clicked)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
    }

    void Footer(Gui gui)
    {
        if (gui.Button(localization.T("Close")).Width(Theme.Scale(80f)).Height(Theme.Scale(28f)).Clicked)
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
