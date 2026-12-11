namespace Turian.Tests;

/// <summary>
/// Localization lives in its own repository. Turian consumes the MASS4.Localization package (or the local checkout
/// named by <c>LocalizationLocalPath</c>) and never carries its source. Only the projects in
/// <c>AllowedDirectReferences</c> may reference it directly.
/// </summary>
public sealed class LocalizationBoundaryTests
{
    static readonly string[] Roots = ["Turian", "Gaya", "Turian.Tests", "Guinevere.Chart"];

    // Adding a project to this allowlist is an owner-visible change.
    static readonly string[] AllowedDirectReferences = ["Turian.Editor.Core.csproj", "Gaya.Plugin.Turian.csproj"];

    /// <summary>No project in the repository defines a MASS4.Localization package or is named after one.</summary>
    [Fact]
    public void NoProjectDefinesTheLocalizationPackage()
    {
        var offenders = Files("*.csproj")
            .Where(static path => Path.GetFileName(path).StartsWith("MASS4.Localization", StringComparison.Ordinal)
                                  || XDocument.Load(path).Descendants("PackageId")
                                      .Any(static id => id.Value.StartsWith("MASS4.Localization", StringComparison.Ordinal)))
            .ToArray();

        Assert.True(offenders.Length == 0, $"Localization is an external package: {string.Join("; ", offenders)}.");
    }

    /// <summary>Projects reference localization only as the package or through <c>LocalizationLocalPath</c>.</summary>
    [Fact]
    public void ProjectsReferenceLocalizationOnlyAsPackageOrLocalCheckout()
    {
        var offenders = Files("*.csproj")
            .SelectMany(static path => XDocument.Load(path).Descendants()
                .Where(static element => element.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
                .Where(static include => include.Contains("Localization", StringComparison.Ordinal))
                .Where(static include => !include.StartsWith("$(LocalizationLocalPath)/", StringComparison.Ordinal)
                                         && !include.StartsWith("MASS4.Localization", StringComparison.Ordinal))
                .Select(include => $"{Path.GetFileName(path)} → {include}"))
            .ToArray();

        Assert.True(offenders.Length == 0, $"Unexpected localization reference: {string.Join("; ", offenders)}.");
    }

    /// <summary>Only the allowlisted projects reference localization directly, and each one still does.</summary>
    [Fact]
    public void OnlyAllowlistedProjectsReferenceLocalizationDirectly()
    {
        var references = Files("*.csproj")
            .SelectMany(static path => XDocument.Load(path).Descendants()
                .Where(static element => element.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
                .Where(static include => include.StartsWith("MASS4.Localization", StringComparison.Ordinal)
                                         || include.StartsWith("$(LocalizationLocalPath)/", StringComparison.Ordinal))
                .Select(include => (Project: Path.GetFileName(path), Include: include)))
            .ToArray();

        var offenders = references
            .Where(reference => !AllowedDirectReferences.Contains(reference.Project))
            .Select(reference => $"{reference.Project} → {reference.Include}")
            .ToArray();
        Assert.True(offenders.Length == 0,
            $"Not allowed to reference localization directly; ask the owner to extend AllowedDirectReferences: {string.Join("; ", offenders)}.");

        var referencing = references.Select(reference => reference.Project).ToHashSet();
        var stale = AllowedDirectReferences.Where(name => !referencing.Contains(name)).ToArray();
        Assert.True(stale.Length == 0,
            $"Allowlisted projects no longer reference localization; remove them from AllowedDirectReferences: {string.Join("; ", stale)}.");
    }

    /// <summary>No source file declares the library's namespace.</summary>
    [Fact]
    public void NoSourceDeclaresTheLocalizationNamespace()
    {
        var declaration = new Regex(@"^\s*namespace\s+MASS4\.Localization\b", RegexOptions.Multiline);
        var offenders = Files("*.cs")
            .Where(path => declaration.IsMatch(File.ReadAllText(path)))
            .ToArray();

        Assert.True(offenders.Length == 0, $"Localization source found in Turian: {string.Join("; ", offenders)}.");
    }

    /// <summary>The engine, the editor core and the CLI know no project string-table format; the localization brick does.</summary>
    [Fact]
    public void CoreKnowsNoStringTableFormat()
    {
        // The OAP audio header has its own StringTableOffset/Size fields, which are unrelated.
        var format = new Regex("StringTable(?!Offset|Size)|l10n\\.json|xliff", RegexOptions.IgnoreCase);
        var core = new[] { "Engine", "Editor/Core", "Editor/CLI" }
            .Select(static name => Path.Combine("Turian", name).Replace('/', Path.DirectorySeparatorChar));
        var offenders = Files("*.cs")
            .Where(path => core.Any(name => path.Contains(Path.DirectorySeparatorChar + name + Path.DirectorySeparatorChar,
                StringComparison.Ordinal)))
            .Where(path => format.IsMatch(File.ReadAllText(path)))
            .ToArray();

        Assert.True(offenders.Length == 0, $"String tables belong to the localization brick: {string.Join("; ", offenders)}.");
    }

    static IEnumerable<string> Files(string pattern)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Turian.slnx")))
        {
            root = root.Parent;
        }

        Assert.SkipWhen(root is null, "Test binaries are outside the repository; source scan not applicable.");
        var separator = Path.DirectorySeparatorChar;
        return Roots.Select(name => Path.Combine(root.FullName, name)).Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{separator}bin{separator}", StringComparison.Ordinal)
                           && !path.Contains($"{separator}obj{separator}", StringComparison.Ordinal));
    }
}
