using System.Globalization;

namespace Gaya.Host;

public sealed partial class Workbench
{
    UiBlockerProgress? frameProgress;

    void RenderBlocker(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            frameProgress = app.Services.GetService(typeof(IUiBlocker)) is IUiBlocker { IsBlocked: true } blocker
                ? blocker.Progress ?? new UiBlockerProgress(blocker.Message)
                : null;
        }

        if (frameProgress is not { } progress)
        {
            return;
        }

        gui.RequestFrame();

        using (gui.Node(gui.ScreenRect.W, gui.ScreenRect.H, "__uiBlocker")
                   .AbsoluteScreen(0, 0).Direction(Axis.Vertical).AlignContentX(0.5f).AlignContentY(0.5f)
                   .BlockInput().Enter())
        {
            gui.SetZIndex(10_000);
            gui.DrawBackgroundRect(Theme.Scrim);
            ProgressCard(gui, progress);
        }
    }

    void ProgressCard(Gui gui, UiBlockerProgress progress)
    {
        var t = Theme;
        var width = Math.Max(1, Math.Min(t.DialogWidth, gui.ScreenRect.W - (t.Gap * 4f)));
        using (gui.Node(width, -1, "__uiBlocker/card").Direction(Axis.Vertical)
                   .Padding(t.Padding * 4f).Gap(t.Gap * 2f).Enter())
        {
            gui.DrawBackgroundRect(t.Panel, t.Radius * 2f);
            gui.DrawRectBorder(gui.CurrentNode.Rect, t.Border, 1, t.Radius * 2f);
            gui.DrawText(T(progress.Title), t.FontSizeDisplay, t.Ink, centerInRect: false);
            if (progress.Detail.Length > 0)
            {
                gui.DrawText(progress.Detail, color: t.InkDim, centerInRect: false);
            }

            using (gui.Node(-1, t.Gap, "__uiBlocker/progress").ExpandWidth().Enter())
            {
                gui.ProgressBar(progress.Fraction).ExpandWidth().Height(t.Gap);
            }

            ProgressSummary(gui, progress);
            if (progress.Cancel is { } cancel)
            {
                CancelButton(gui, cancel);
            }
        }
    }

    void CancelButton(Gui gui, Action cancel)
    {
        var t = Theme;
        using (gui.Node(-1, t.MenuHeight, "__uiBlocker/actions").ExpandWidth().Direction(Axis.Horizontal).Enter())
        {
            gui.Node().ExpandWidth();
            if (gui.Button(T("Cancel"), id: "__uiBlocker/cancel").Width(t.LabelWidth).Height(t.MenuHeight).Clicked)
            {
                cancel();
            }
        }
    }

    void ProgressSummary(Gui gui, UiBlockerProgress progress)
    {
        var t = Theme;
        using (gui.Node(-1, -1, "__uiBlocker/summary").ExpandWidth().Direction(Axis.Horizontal).Enter())
        {
            gui.DrawText($"{progress.Elapsed.TotalSeconds:0}s", t.FontSizeSmall, t.InkDim, centerInRect: false);
            gui.Node().ExpandWidth();
            var counter = progress.Counter;
            if (progress.Fraction is { } fraction)
            {
                counter = $"{counter}  {fraction.ToString("P0", CultureInfo.InvariantCulture)}".Trim();
            }

            if (counter.Length > 0)
            {
                gui.DrawText(counter, t.FontSizeSmall, t.InkDim, centerInRect: false);
            }
        }
    }
}
