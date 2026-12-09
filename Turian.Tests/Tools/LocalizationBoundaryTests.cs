namespace Turian.Tests;

/// <summary>
/// Localization lives in its own repository. Turian consumes the MASS4.Localization package (or the local checkout
/// named by <c>LocalizationLocalPath</c>) and never carries its source.
/// </summary>
public sealed class LocalizationBoundaryTests
{
    static readonly string[] Roots = ["Turian", "Gaya", "Turian.Tests", "Guinevere.Chart"];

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
