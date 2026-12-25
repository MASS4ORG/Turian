namespace Gaya.Plugin.Turian;

/// <summary>
/// The versions a registry lists of a brick, as the inspector offers them: newest first, each marked when it is in
/// use, downloaded, deprecated or withdrawn, with the one the user picked.
/// </summary>
sealed class BrickVersionChoice
{
    readonly (string Version, string[] Marks)[] versions;

    /// <summary>Builds the choice for a brick, starting on the version in use, else the newest.</summary>
    /// <param name="brick">The brick.</param>
    public BrickVersionChoice(CatalogBrick brick)
    {
        versions = [.. brick.Versions.Select(v =>
            (v.Version, new[] { UsageMark(brick, v), StatusMark(v) }.OfType<string>().ToArray()))];
        Picked = versions.FirstOrDefault(v => brick.IsInstalled && v.Version == brick.InstalledVersion).Version
            ?? versions.FirstOrDefault().Version;
    }

    /// <summary>The picked version, or null when there is none.</summary>
    public string? Picked { get; set; }

    /// <summary>The versions, newest first, each with its marks, such as "in use".</summary>
    /// <param name="translate">Translates a mark.</param>
    /// <returns>One option per version.</returns>
    public IEnumerable<ValueOption<string>> Options(Func<string, string> translate) => versions.Select(v =>
    {
        var marks = string.Join(", ", v.Marks.Select(translate));
        return new ValueOption<string>(marks.Length == 0 ? v.Version : $"{v.Version} · {marks}", v.Version);
    });

    static string? UsageMark(CatalogBrick brick, ListedVersion version) =>
        brick.IsInstalled && brick.InstalledVersion == version.Version ? "in use"
        : brick.Downloads.Any(d => d.Version == version.Version) ? "downloaded" : null;

    static string? StatusMark(ListedVersion version) =>
        version.Yanked ? "withdrawn" : version.Deprecation is not null ? "deprecated" : null;
}
