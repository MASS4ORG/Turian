namespace Gaya.Plugin.Turian;

sealed partial class AssetBrowserPanel
{
    readonly Dictionary<string, Icon> presentationIcons = new(StringComparer.Ordinal);
    void Append(AssetEntry entry, int depth)
    {
        if (frameMode == AssetBrowserViewMode.Split && !entry.IsDirectory)
        {
            return;
        }

        var projectRoot = settings.Settings!.ProjectAbsoluteDir;
        var packagesRoot = Path.Combine(projectRoot, ProjectManifest.DirectoryName);
        var label = entry.AbsolutePath == packagesRoot
            ? T("Bricks")
            : entry.ParentPath == packagesRoot
                ? brickTree.DisplayName(entry.AbsolutePath)
                : DisplayName(entry.AbsolutePath);
        rows.Add(new TreeItem(
            entry.AbsolutePath,
            label,
            depth,
            entry.IsDirectory,
            Icon: IconFor(entry, depth),
            Tag: entry));

        if (!entry.IsDirectory)
        {
            return;
        }

        foreach (var child in ChildrenOf(entry.AbsolutePath))
        {
            Append(child, depth + 1);
        }
    }

    /// <summary>
    /// Draws a row's icon. The open state is read when the row is drawn, since folding a row does not rebuild the
    /// rows; a negative depth marks a row that cannot fold.
    /// </summary>
    Action<Gui> IconFor(AssetEntry entry, int depth) => gui => DrawPreview(gui, entry,
        depth >= 0 && entry.IsDirectory && !state.IsCollapsed(entry.AbsolutePath, depth),
        ThemeTokens.Current.Scale(ThemeTokens.Current.RowHeight) - 4f);

    void FavoriteCell(Gui gui, TreeItem item)
    {
        if (item.Tag is not AssetEntry entry) { return; }

        var favorite = favorites!.Paths.Contains(entry.AbsolutePath);
        var clicked = gui.Button(Content.Build(() => gui.ThemedIcon(Icons.Favorite,
                ThemeTokens.Current.Text(13), favorite ? 1f : 0.5f))
            .Labeled(favorite ? T("Remove favorite") : T("Add favorite")), id: "favorite");
        gui.Tooltip(clicked, favorite ? T("Remove favorite") : T("Add favorite"));
        if (clicked) { SetFavorites([entry], !favorite); }
    }

    void DrawPreview(Gui gui, AssetEntry entry, bool expanded, float size)
    {
        TrackFileDropFolder(gui, entry);
        var image = !entry.IsDirectory
            ? thumbnails.RequestImage(entry, thumbnailRevisions.GetValueOrDefault(entry.AbsolutePath, "")) : null;
        if (image is not null)
        {
            var scale = size / Math.Max(image.Width, image.Height);
            gui.Image(image, image.Width * scale, image.Height * scale);
        }
        else
        {
            DrawAssetIcon(gui, entry, expanded, size);
        }
    }

    /// <summary>
    /// The icon id of an asset that has no preview: a folder or a file whose kind has no icon of its own takes the
    /// file icon theme's choice, and a kind with its own icon keeps it. Text and script files take the theme's icon
    /// for their name, and their kind's icon when the theme only has its default file icon.
    /// </summary>
    internal string IconIdFor(AssetEntry entry, bool expanded)
    {
        var name = Path.GetFileName(entry.AbsolutePath);
        var type = entry.IsDirectory ? null : types.Resolve(entry.AbsolutePath);
        var own = type?.DefaultIcon;
        if (own is not null && own != Icons.AssetFile)
        {
            return type!.Id is AssetTypeIds.Text or AssetTypeIds.Script ? ThemedOr(own, name) : own;
        }

        return entry.IsDirectory
            ? fileIcons?.ForFolder(name, expanded, entry.ParentPath is null) ?? Icons.AssetFolder
            : fileIcons?.ForFile(name) ?? Icons.AssetFile;
    }

    // A name with no extension or language matches nothing, so the theme answers it with its default file icon.
    string ThemedOr(string typeIcon, string fileName)
    {
        if (fileIcons is null)
        {
            return typeIcon;
        }

        var themed = fileIcons.ForFile(fileName);
        return themed == fileIcons.ForFile("unassociated") ? typeIcon : themed;
    }

    void DrawAssetIcon(Gui gui, AssetEntry entry, bool expanded, float size)
    {
        if (types.PresentationFor(entry) is { } presentation)
        {
            var presentedIcon = PresentationIcon(gui, presentation);
            var color = presentation.Color;
            gui.Icon(presentedIcon, size * 0.8f, GuiColor.FromArgb(color.A, color.R, color.G, color.B));
            return;
        }
        var icon = IconIdFor(entry, expanded);
        if (gui.ResolveIcon(icon) is null)
        {
            icon = entry.IsDirectory ? Icons.AssetFolder : Icons.AssetFile;
        }
        gui.ThemedIcon(icon, size * 0.8f, entry.IsDirectory ? 1f : 0.8f);
    }

    Icon? PresentationIcon(Gui gui, AssetTypePresentation presentation)
    {
        var presentedIcon = gui.ResolveIcon(presentation.Icon);
        if (presentedIcon is null && presentation.ImageData is { } encoded)
        {
            if (!presentationIcons.TryGetValue(presentation.Id, out presentedIcon)
                && SKImage.FromEncodedData(encoded) is { } decoded)
            {
                presentationIcons[presentation.Id] = presentedIcon = Icon.FromImage(decoded);
            }
        }
        if (presentedIcon is null && presentation.Glyph is { } glyph)
        {
            if (!presentationIcons.TryGetValue(glyph, out presentedIcon))
            {
                presentationIcons[glyph] = presentedIcon = Icon.FromGlyph(glyph);
            }
        }
        return presentedIcon;
    }

    IEnumerable<AssetEntry> ChildrenOf(string? parentPath) => parentPath is null
        ? entries.Where(static entry => entry.ParentPath is null)
        : children.GetValueOrDefault(parentPath) ?? [];

    void OnClick(TreeViewEvent e)
    {
        if (e.Item.Id == FavoritesFolderPath)
        {
            NavigateTo(FavoritesFolderPath);
            return;
        }
        if (e.Item.Tag is not AssetEntry entry)
        {
            return;
        }

        if (e.Button == MouseButton.Right) { TreeContextMenu(entry); return; }

        if (e.Button != MouseButton.Left)
        {
            return;
        }

        if (entry.IsDirectory)
        {
            NavigateTo(entry.AbsolutePath);
            return;
        }

        TreeActivation(entry, e.ClickCount);
    }

    void TreeActivation(AssetEntry entry, int clicks)
    {
        if (clicks >= 2 && opener.CanOpen(entry))
        {
            opener.Open(entry);
        }
        else
        {
            InspectSelection();
        }
    }

    void TreeContextMenu(AssetEntry entry)
    {
        if (!state.SelectedIds.Contains(entry.AbsolutePath))
        {
            state.SelectedId = entry.AbsolutePath;
        }

        InspectSelection();
        menuEntry = entry;
        menuAt = pointer;
        menuOpen = true;
    }

    void OnEmptyClick(MouseButton button)
    {
        if (button != MouseButton.Right)
        {
            return;
        }

        menuEntry = null;
        menuAt = pointer;
        menuOpen = true;
    }

}
