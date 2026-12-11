namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws a brick's presentation in the Bricks inspector: the rendered README, a strip of screenshot thumbnails with
/// the cover first (a click enlarges one in an overlay with its caption) and video posters that open their link in
/// the browser. Files arrive in the background; a missing or undecodable image draws a placeholder.
/// </summary>
sealed class BrickPresentationDrawer : IPropertyDrawer
{
    const float thumbWidth = 112f;
    const float thumbHeight = 70f;

    /// <summary>The shared drawer.</summary>
    public static readonly BrickPresentationDrawer Instance = new();

    /// <summary>Whether the drawer takes a field: a brick's presentation handle.</summary>
    /// <param name="field">The field.</param>
    /// <returns>True for a <see cref="BrickPresentationHandle"/>.</returns>
    public static bool Takes(FormField field) => field.ValueType == typeof(BrickPresentationHandle);

    /// <inheritdoc />
    public void Draw(Gui gui, FormField field, string id, FormRenderContext context) => DrawValue(gui, field, id, context);

    /// <inheritdoc />
    public bool DrawValue(Gui gui, FormField field, string id, FormRenderContext context)
    {
        if (field.GetValue() is not BrickPresentationHandle handle)
        {
            return false;
        }

        var theme = ThemeTokens.Current;
        using (gui.Node(-1, -1, id).ExpandWidth().Direction(Axis.Vertical).Gap(theme.Scale(8f)).Enter())
        {
            if (handle.Media is not { } media)
            {
                if (handle.Loading)
                {
                    gui.DrawText(Words(context)("Loading…"), theme.Text(11f), theme.InkDim, centerInRect: false);
                }
                else
                {
                    Strip(gui, handle, id, context);
                }

                return true;
            }

            Strip(gui, handle, id, context);
            if (media.Readme is { } readme)
            {
                var link = gui.Markdown(readme, style: Style(theme), images: source => Inline(handle, source, theme)).ClickedLink;
                if (link is not null)
                {
                    OpenLink(link);
                }
            }

            Enlarged(gui, handle, Words(context));
        }

        return true;
    }

    // Guinevere's scope text color defaults to black, so the theme's colors are passed explicitly.
    static MarkdownStyle Style(ThemeTokens theme) => new()
    {
        Text = theme.Ink,
        Muted = theme.InkDim,
        Link = theme.Link,
        Rule = theme.Border,
        Syntax = theme.IsDark ? SyntaxTheme.Dark : SyntaxTheme.Light,
    };

    static Func<string, string> Words(FormRenderContext context) => context.Translate ?? (static text => text);

    void Strip(Gui gui, BrickPresentationHandle handle, string id, FormRenderContext context)
    {
        if (handle.Images.Count == 0 && handle.Videos.Count == 0)
        {
            return;
        }

        var theme = ThemeTokens.Current;
        using (gui.Node(-1, -1, $"{id}/strip").ExpandWidth().Direction(Axis.Horizontal).Wrap(0).Gap(theme.Scale(6f)).Enter())
        {
            DrawImages(gui, handle, id, Words(context));
            DrawVideos(gui, handle, id, Words(context));
        }
    }

    static void DrawImages(Gui gui, BrickPresentationHandle handle, string id, Func<string, string> words)
    {
        foreach (var image in handle.Images)
        {
            if (Thumbnail(gui, handle, image.Path, $"{id}/shot/{image.Path}", image.Caption, play: false, words))
            {
                handle.Enlarged = image.Path;
            }
        }
    }

    static void DrawVideos(Gui gui, BrickPresentationHandle handle, string id, Func<string, string> words)
    {
        foreach (var video in handle.Videos)
        {
            if (Thumbnail(gui, handle, video.Poster, $"{id}/video/{video.Url}", video.Caption ?? video.Url, play: true, words))
            {
                OpenLink(video.Url);
            }
        }
    }

    // One thumbnail, or a placeholder when its image is missing; true when it was clicked.
    static bool Thumbnail(Gui gui, BrickPresentationHandle handle, string? path, string id, string? caption, bool play,
        Func<string, string> words)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node(theme.Scale(thumbWidth), theme.Scale(thumbHeight), id).BlockInput().AlignContentX(0.5f)
                   .AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            var bitmap = path is null ? null : handle.ImageAt(path);
            DrawThumbnailImage(gui, theme, bitmap, hot);
            DrawThumbnailLabel(gui, theme, bitmap, play, words);
            DrawThumbnailCaption(gui, caption);
            return gui.Pass == Pass.Pass2Render && hot && interactable.OnClick();
        }
    }

    static void DrawThumbnailImage(Gui gui, ThemeTokens theme, Bitmap? bitmap, bool hot)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }
        gui.DrawBackgroundRect(hot ? theme.Hover : theme.Chrome, 3f);
        if (bitmap is not null)
        {
            gui.DrawImage(bitmap.Image, gui.CurrentNode.Rect);
        }
    }

    static void DrawThumbnailLabel(Gui gui, ThemeTokens theme, Bitmap? bitmap, bool play, Func<string, string> words)
    {
        if (bitmap is null)
        {
            gui.DrawText(words(play ? "Video" : "No image"), theme.Text(10f), theme.InkDim);
        }
        else if (play)
        {
            gui.DrawText("▶", theme.Text(20f), theme.Ink);
        }
    }

    static void DrawThumbnailCaption(Gui gui, string? caption)
    {
        if (caption is not null)
        {
            gui.Tooltip(gui.CurrentNode, caption, maxWidth: 320);
        }
    }

    static void Enlarged(Gui gui, BrickPresentationHandle handle, Func<string, string> words)
    {
        if (handle.Enlarged is not { } path)
        {
            return;
        }

        var theme = ThemeTokens.Current;
        var open = true;
        var caption = handle.Images.FirstOrDefault(i => i.Path == path)?.Caption;
        gui.Dialog(ref open, caption ?? path, () =>
        {
            if (handle.ImageAt(path) is { } bitmap)
            {
                var scale = Math.Min(1f, Math.Min(theme.Scale(720f) / bitmap.Width, theme.Scale(460f) / bitmap.Height));
                gui.Image(bitmap.Image, bitmap.Width * scale, bitmap.Height * scale);
            }
            else
            {
                gui.DrawText(words("No image"), theme.Text(12f), theme.InkDim);
            }
        });
        if (!open)
        {
            handle.Enlarged = null;
        }
    }

    // A README image at its own size, capped to the inspector's width.
    static RichTextImage? Inline(BrickPresentationHandle handle, string source, ThemeTokens theme)
    {
        if (handle.ImageAt(source) is not { } bitmap)
        {
            return null;
        }

        var scale = Math.Min(1f, theme.Scale(320f) / bitmap.Width);
        return new RichTextImage(bitmap.Image, bitmap.Width * scale, bitmap.Height * scale);
    }

    // Only web addresses leave the studio; a README cannot start a program or open a file.
    static void OpenLink(string link)
    {
        if (WebUri(link) is not { } uri)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // No browser is registered; the link stays unopened.
        }
    }

    // The link as an absolute http or https address, or null for anything else.
    static Uri? WebUri(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri : null;
}
