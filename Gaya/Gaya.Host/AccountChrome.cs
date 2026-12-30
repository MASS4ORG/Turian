using System.Globalization;
using System.Numerics;
using SkiaSharp;

namespace Gaya.Host;

/// <summary>Shows the MASS4 account and its actions in the workbench title bar.</summary>
sealed class AccountChrome(Mass4Account account) : IDisposable
{
    const string NodeId = "account";
    static ThemeTokens Theme => ThemeTokens.Current;
    static float RowHeight => Theme.RowHeight + Theme.Gap;
    static float MenuWidth => Theme.MenuWidth;

    Mass4AccountProfile? profile;
    SKImage? avatar;
    bool signingIn;
    bool loadingPhoto;
    string? error;
    bool open;
    Vector2 popupPosition;

    internal AccountChrome() : this(new Mass4Account())
    {
    }

    internal void Render(Gui gui, IShellLocalization? localization)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            SyncAccount();
        }

        if (signingIn || loadingPhoto)
        {
            gui.RequestFrameIn(0.25);
        }

        RenderButton(gui, localization);
        var rows = profile is null ? 1 : string.IsNullOrEmpty(profile.Email) ? 3 : 4;
        rows += error is null ? 0 : 1;

        var close = false;
        gui.Popup(ref open, () => close = RenderMenu(gui, localization), position: popupPosition)
            .Width(MenuWidth).Height(rows * RowHeight + Theme.RowHeight);
        if (close)
        {
            open = false;
        }
    }

    void SyncAccount()
    {
        // Read before the snapshot: once this is false, the snapshot already holds the photo.
        loadingPhoto = account.IsLoadingPhoto;
        var snapshot = account.Snapshot();
        if (!ReferenceEquals(profile, snapshot.Profile))
        {
            avatar?.Dispose();
            avatar = CreateAvatar(snapshot.Profile?.Photo);
        }

        (profile, signingIn, error) = snapshot;
    }

    /// <summary>Releases the account session and any pending sign-in.</summary>
    public void Dispose()
    {
        avatar?.Dispose();
        avatar = null;
        account.Dispose();
    }

    void RenderButton(Gui gui, IShellLocalization? localization)
    {
        using var button = gui.Node(-1, RowHeight, NodeId + "/button").Width(Size.FitContent())
            .Direction(Axis.Horizontal).Padding(8, 0).Gap(6).AlignContentY(0.5f).Enter();
        var anchor = gui.CurrentNode.Rect;
        if (profile is { } identity)
        {
            RenderAvatar(gui, identity.Name);
        }
        else
        {
            gui.DrawText(T(localization, signingIn ? L("Signing in…") : L("Sign In")), centerInRect: false);
            gui.Icon(gui.ResolveIcon(Icons.CaretDown), Theme.FontSizeTiny, null, 0.7f);
        }

        gui.Tooltip(gui.CurrentNode, profile?.Name ?? T(localization, L("MASS4 account")), maxWidth: 400);
        if (Activated(gui))
        {
            popupPosition = new Vector2(Math.Clamp(anchor.X + anchor.W - MenuWidth, 0,
                Math.Max(0, gui.ScreenRect.W - MenuWidth)), anchor.Y + anchor.H);
            open = !open;
        }
    }

    void RenderAvatar(Gui gui, string name)
    {
        var size = Theme.RowHeight;
        using var node = gui.Node(size, size, NodeId + "/avatar").Enter();
        if (avatar is { } image)
        {
            gui.DrawImage(image);
            return;
        }

        var rect = gui.CurrentNode.Rect;
        gui.DrawCircleFilled(rect.Center, rect.W / 2, Theme.Hover);
        var initial = StringInfo.GetNextTextElement(name.Trim()).ToUpperInvariant();
        gui.DrawText(initial.Length == 0 ? "?" : initial, color: Theme.Ink);
    }

    internal static SKImage? CreateAvatar(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || !FitsAvatar(codec.Info))
        {
            return null;
        }

        using var bitmap = SKBitmap.Decode(codec);
        return bitmap is null ? null : CircleCrop(bitmap);
    }

    static bool FitsAvatar(SKImageInfo info) => info.Width is > 0 and <= 1024 && info.Height is > 0 and <= 1024;

    static SKImage CircleCrop(SKBitmap bitmap)
    {
        const int size = 256;
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        using var clip = new SKPathBuilder();
        clip.AddCircle(size / 2f, size / 2f, size / 2f);
        using var path = clip.Detach();
        canvas.ClipPath(path, antialias: true);
        var side = Math.Min(bitmap.Width, bitmap.Height);
        var source = SKRect.Create((bitmap.Width - side) / 2f, (bitmap.Height - side) / 2f, side, side);
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, source, SKRect.Create(size, size), new SKSamplingOptions(SKFilterMode.Linear));
        return surface.Snapshot();
    }

    bool RenderMenu(Gui gui, IShellLocalization? localization)
    {
        using var menu = gui.Node().Expand().Direction(Axis.Vertical).Enter();
        var close = profile is { } identity ? RenderProfile(gui, localization, identity) : RenderSignIn(gui, localization);
        if (error is { } failure)
        {
            TextRow(gui, T(localization, failure), "error", Theme.Error);
        }

        return close;
    }

    bool RenderProfile(Gui gui, IShellLocalization? localization, Mass4AccountProfile identity)
    {
        TextRow(gui, identity.Name, "name", Theme.Ink);
        if (!string.IsNullOrEmpty(identity.Email))
        {
            TextRow(gui, identity.Email, "email", Theme.InkDim);
        }

        if (ActionRow(gui, T(localization, L("Manage Account…")), "manage"))
        {
            account.ManageAccount();
        }

        if (!ActionRow(gui, T(localization, L("Sign Out")), "sign-out"))
        {
            return false;
        }

        account.SignOut();
        return true;
    }

    bool RenderSignIn(Gui gui, IShellLocalization? localization)
    {
        if (signingIn)
        {
            if (ActionRow(gui, T(localization, L("Cancel Sign In")), "cancel"))
            {
                account.CancelSignIn();
            }
        }
        else if (ActionRow(gui, T(localization, L("Sign In to MASS4…")), "sign-in"))
        {
            account.SignIn();
        }

        return false;
    }

    static string T(IShellLocalization? localization, string text) => localization?.T(text) ?? text;

    static void TextRow(Gui gui, string text, string id, Color color)
    {
        using (gui.Node(-1, RowHeight, NodeId + "/" + id).ExpandWidth().Padding(8, 0)
                   .AlignContentY(0.5f).Enter())
        {
            gui.DrawText(text, color: color, centerInRect: false, clip: true);
            gui.Tooltip(gui.CurrentNode, text, maxWidth: 400);
        }
    }

    static bool ActionRow(Gui gui, string text, string id)
    {
        using (gui.Node(-1, RowHeight, NodeId + "/" + id).ExpandWidth().Padding(8, 0)
                   .AlignContentY(0.5f).Enter())
        {
            gui.DrawText(text, color: Theme.Ink, centerInRect: false);
            return Activated(gui);
        }
    }

    static bool Activated(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return false;
        }

        gui.RegisterFocusable(canReceiveFocus: true, isInteractable: true);
        var interaction = gui.GetInteractable();
        var focused = gui.HasFocus();
        if (interaction.OnHover() || focused)
        {
            gui.DrawBackgroundRect(Theme.Hover, 2);
        }

        if (interaction.OnClick())
        {
            gui.RequestFocus(FocusReason.Mouse);
            return true;
        }

        return focused && (gui.IsAcceptPressed || gui.ControlActivation?.IsActivated(gui.CurrentNode.Id) == true);
    }
}
