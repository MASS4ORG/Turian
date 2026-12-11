namespace Gaya.Plugin.Turian;

/// <summary>
/// The versions a registry lists of a brick, as the inspector offers them: newest first, each marked when it is in
/// use, downloaded, deprecated or withdrawn, with the one the user picked.
/// </summary>
sealed class BrickVersionChoice
{
    /// <summary>Builds the choice for a brick, starting on the version in use, else the newest.</summary>
    /// <param name="brick">The brick.</param>
    public BrickVersionChoice(CatalogBrick brick)
    {
        Versions = [.. brick.Versions.Select(static v => v.Version)];
        Marks = [.. brick.Versions.Select(v => new[] { UsageMark(brick, v), StatusMark(v) }.OfType<string>().ToArray())];
        Selected = Math.Max(0, Array.IndexOf(Versions, brick.IsInstalled ? brick.InstalledVersion : null));
    }

    /// <summary>The versions, newest first.</summary>
    public string[] Versions { get; }

    /// <summary>The English marks of each version, such as "in use", translated where the dropdown is drawn.</summary>
    public string[][] Marks { get; }

    /// <summary>The index of the picked version.</summary>
    public int Selected { get; set; }

    /// <summary>The picked version, or null when there is none.</summary>
    public string? Picked => Selected >= 0 && Selected < Versions.Length ? Versions[Selected] : null;

    /// <summary>What the dropdown shows for each version.</summary>
    /// <param name="translate">Translates a mark.</param>
    /// <returns>One label per version.</returns>
    public string[] LabelsIn(Func<string, string> translate) =>
        [.. Versions.Select((version, index) => Label(version, Marks[index], translate))];

    static string Label(string version, string[] marks, Func<string, string> translate)
    {
        var label = string.Join(", ", marks.Select(translate));
        return label.Length == 0 ? version : $"{version} · {label}";
    }

    static string? UsageMark(CatalogBrick brick, ListedVersion version) =>
        brick.IsInstalled && brick.InstalledVersion == version.Version ? "in use"
        : brick.Downloads.Any(d => d.Version == version.Version) ? "downloaded" : null;

    static string? StatusMark(ListedVersion version) =>
        version.Yanked ? "withdrawn" : version.Deprecation is not null ? "deprecated" : null;
}

/// <summary>Draws a <see cref="BrickVersionChoice"/> as a labelled dropdown.</summary>
sealed class BrickVersionDrawer : IPropertyDrawer
{
    /// <summary>The shared drawer.</summary>
    public static readonly BrickVersionDrawer Instance = new();

    /// <summary>Whether the drawer takes a field: a brick's version choice.</summary>
    /// <param name="field">The field.</param>
    /// <returns>True for a <see cref="BrickVersionChoice"/>.</returns>
    public static bool Takes(FormField field) => field.ValueType == typeof(BrickVersionChoice);

    static Func<string, string> Translate(FormRenderContext context) => context.Translate ?? (static text => text);

    /// <inheritdoc />
    public void Draw(Gui gui, FormField field, string id, FormRenderContext context) =>
        FormControls.Row(gui, field.Label, id, () => DrawValue(gui, field, id, context));

    /// <inheritdoc />
    public bool DrawValue(Gui gui, FormField field, string id, FormRenderContext context)
    {
        if (field.GetValue() is not BrickVersionChoice choice || choice.Versions.Length == 0)
        {
            return false;
        }

        var theme = ThemeTokens.Current;
        var selected = choice.Selected;
        gui.Dropdown([.. choice.LabelsIn(Translate(context))], ref selected, placeholder: Translate(context)("Version"), maxVisibleItems: 10, id: $"{id}/versions")
            .ExpandWidth().Height(theme.Scale(theme.RowHeight));
        choice.Selected = selected;
        return true;
    }
}
