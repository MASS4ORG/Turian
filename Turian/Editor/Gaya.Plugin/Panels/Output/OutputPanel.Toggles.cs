namespace Gaya.Plugin.Turian;

sealed partial class OutputPanel
{
    const int countCap = 999;

    /// <summary>Draws the independent severity filters as one accessible multi-select button group.</summary>
    void SeverityGroup(Gui gui, float height)
    {
        var selected = new HashSet<int>();
        if (showErrors)
        {
            selected.Add(0);
        }

        if (showWarnings)
        {
            selected.Add(1);
        }

        if (showInformation)
        {
            selected.Add(2);
        }

        if (showLog)
        {
            selected.Add(3);
        }

        ButtonGroupItem Item(string key, string label, string icon, int count) =>
            new(Content.Build(() =>
            {
                using (gui.Node().Direction(Axis.Horizontal).Gap(Theme.Spacing).AlignContentY(0.5f).Enter())
                {
                    _ = gui.ThemedIcon(icon, Theme.FontSizeLarge);
                    gui.DrawText(CountLabel(count), Theme.FontSizeTiny, Theme.Ink);
                }
            }).Labeled($"{localization.T(label)} {CountLabel(count)}"), Id: key);

        gui.ButtonGroup(selected,
        [
            Item("errors", L("Errors"), Icons.LogError, counts.Errors),
            Item("warnings", L("Warnings"), Icons.LogWarning, counts.Warnings),
            Item("information", L("Information"), Icons.LogInfo, counts.Information),
            Item("debug", L("Debug"), Icons.LogDebug, counts.Debug),
        ], id: toggleId).Height(height);

        showErrors = selected.Contains(0);
        showWarnings = selected.Contains(1);
        showInformation = selected.Contains(2);
        showLog = selected.Contains(3);
    }

    /// <summary>A count as shown beside a toggle: exact up to 999, then capped so the toggle keeps its width.</summary>
    internal static string CountLabel(int count) => count > countCap
        ? $"{countCap.ToString(CultureInfo.InvariantCulture)}+"
        : count.ToString(CultureInfo.InvariantCulture);
}
