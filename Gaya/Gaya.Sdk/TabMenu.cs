using System.Numerics;

namespace Gaya.Sdk;

/// <summary>
/// The settings menu of a panel: the hamburger button in the header of its tab, and where the menu opens.
/// </summary>
public static class TabMenu
{
    const float inset = 4f;

    /// <summary>Draws the button that opens a panel's menu, worked with the mouse, Enter or Space.</summary>
    /// <param name="gui">The GUI drawing the header.</param>
    /// <param name="id">The id of the button's node.</param>
    /// <param name="size">The size of the menu, title bar included.</param>
    /// <param name="position">Where the menu goes, set when the button is pressed.</param>
    /// <returns>True in the frame the button is pressed.</returns>
    public static bool Button(Gui gui, string id, Vector2 size, ref Vector2 position)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var theme = ThemeTokens.Current;
        using (gui.Node(theme.Scale(theme.HeaderHeight), -1, id).ExpandHeight().AlignContentX(0.5f)
                   .AlignContentY(0.5f).Enter())
        {
            gui.RegisterFocusable();
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            if (gui.Pass != Pass.Pass2Render)
            {
                return false;
            }

            if (hot)
            {
                gui.DrawBackgroundRect(theme.Hover);
            }

            DrawMenuIcon(gui, theme);
            var anchor = gui.CurrentNode.Rect;
            var focused = gui.HasFocus();
            if (focused)
            {
                gui.DrawRectBorder(anchor, theme.AccentFill);
            }

            if (!interactable.OnClick() && !(focused && (gui.Input.IsKeyPressed(KeyboardKey.Enter)
                    || gui.Input.IsKeyPressed(KeyboardKey.Space))))
            {
                return false;
            }

            position = Clamp(new Vector2(anchor.X, anchor.Y + anchor.H), size.X, size.Y, gui.RootNode!.Rect);
            return true;
        }
    }

    /// <summary>Draws a compact, full-contrast hamburger icon inside the current panel header button.</summary>
    /// <param name="gui">The GUI drawing the header.</param>
    /// <param name="theme">The active theme tokens.</param>
    public static void DrawMenuIcon(Gui gui, ThemeTokens theme)
    {
        ArgumentNullException.ThrowIfNull(gui);
        ArgumentNullException.ThrowIfNull(theme);
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        var bounds = gui.CurrentNode.InnerRect;
        var width = theme.Scale(12f);
        var height = Math.Max(1f, theme.Scale(1.5f));
        var gap = theme.Scale(2f);
        var x = bounds.X + (bounds.W - width) / 2f;
        var y = bounds.Y + (bounds.H - (height * 3f + gap * 2f)) / 2f;
        gui.DrawRect(new Rect(x, y, width, height), theme.Ink);
        gui.DrawRect(new Rect(x, y + height + gap, width, height), theme.Ink);
        gui.DrawRect(new Rect(x, y + (height + gap) * 2f, width, height), theme.Ink);
    }

    /// <summary>
    /// Shifts a menu's top-left corner so the whole menu stays inside the stage. The button that opens
    /// a tab menu sits on the right edge of a tab strip, so without this the menu would hang off the
    /// window's edge — only its left column visible.
    /// </summary>
    /// <param name="position">The corner the menu was anchored at.</param>
    /// <param name="width">The menu's width.</param>
    /// <param name="height">The menu's full height, padding and title bar included.</param>
    /// <param name="stage">The stage the menu must stay inside.</param>
    /// <returns>The adjusted corner.</returns>
    public static Vector2 Clamp(Vector2 position, float width, float height, Rect stage)
    {
        var minX = stage.X + inset;
        var minY = stage.Y + inset;
        var maxX = Math.Max(minX, stage.X + stage.W - width - inset);
        var maxY = Math.Max(minY, stage.Y + stage.H - height - inset);

        return new Vector2(Math.Clamp(position.X, minX, maxX), Math.Clamp(position.Y, minY, maxY));
    }
}
