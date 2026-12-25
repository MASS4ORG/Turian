namespace Gaya.Tests;

/// <summary>
/// Gaya is a standalone platform that happens to live in this repository. It must never depend on
/// Turian: the dependency runs one way, Turian plugins onto Gaya. These tests fail the build the
/// moment a <c>Turian</c> reference appears in <c>Gaya/</c>, so the eventual extraction into its own
/// repository stays mechanical. The source scans start at the folder holding <c>Gaya.slnx</c>.
/// </summary>
public class GayaBoundaryTests
{
    static readonly string[] GayaAssemblies =
        ["Gaya.Attributes", "Gaya.Storage", "Gaya.Sdk", "MASS4.Bricks", "Gaya.Packages.Editor", "Gaya.Host"];

    /// <summary>Generic libraries shared by Gaya and Turian: MASS4.Attributes and the Guinevere generic forms.</summary>
    static readonly string[] SharedLibraries = ["Attributes", "Autoformers"];

    /// <summary>Compiled Gaya assemblies reference no Turian assembly, directly or transitively.</summary>
    [Fact]
    public void GayaAssembliesReferenceNoTurianAssembly()
    {
        var offenders = GayaAssemblies
            .SelectMany(static name => AssemblyClosure.Offenders(Assembly.Load(name), IsTurian))
            .ToArray();

        Assert.True(offenders.Length == 0,
            $"{string.Join("; ", offenders)}. Gaya must not depend on Turian — " +
            "move the shared contract into Gaya.Sdk, or invert it through a service interface.");
    }

    /// <summary>The package format stays usable on its own: it needs only the shared attributes, never the workbench.</summary>
    [Fact]
    public void BricksDependsOnlyOnAttributes()
    {
        var offenders = AssemblyClosure.Offenders(Assembly.Load("MASS4.Bricks"), static reference =>
            reference is "Gaya.Sdk" or "Gaya.Host" or "SkiaSharp"
            || reference.StartsWith("Guinevere", StringComparison.Ordinal)
            || IsTurian(reference));

        Assert.True(offenders.Length == 0,
            $"MASS4.Bricks must stay free of the workbench and UI: {string.Join("; ", offenders)}.");
    }

    /// <summary>
    /// The settings storage stays neutral so any host or tool can share it: it needs only the framework, never another
    /// Gaya assembly, the workbench or the UI.
    /// </summary>
    [Fact]
    public void StorageDependsOnNothingButTheFramework()
    {
        var offenders = AssemblyClosure.Offenders(Assembly.Load("Gaya.Storage"), static reference =>
            !reference.StartsWith("System", StringComparison.Ordinal)
            && !reference.StartsWith("Microsoft", StringComparison.Ordinal)
            && reference is not ("netstandard" or "mscorlib" or "Gaya.Storage"));

        Assert.True(offenders.Length == 0,
            $"Gaya.Storage must stay free of other assemblies: {string.Join("; ", offenders)}.");
    }

    /// <summary>The generic libraries Gaya and Turian build on reference neither of them.</summary>
    [Fact]
    public void SharedLibrariesReferenceNoGayaOrTurian()
    {
        var offenders = SharedLibraries
            .SelectMany(static name => AssemblyClosure.Offenders(Assembly.Load(name), static reference =>
                reference.StartsWith("Gaya.", StringComparison.Ordinal) || IsTurian(reference)))
            .ToArray();

        Assert.True(offenders.Length == 0,
            $"Shared libraries depend on Gaya or Turian: {string.Join("; ", offenders)}.");
    }

    static bool IsTurian(string assembly) => assembly.StartsWith("Turian", StringComparison.Ordinal);

    /// <summary>The contract assembly sits below the host, so a brick that references only it cannot reach the workbench.</summary>
    [Fact]
    public void SdkDoesNotReferenceTheHost()
    {
        var offenders = AssemblyClosure.Offenders(Assembly.Load("Gaya.Sdk"), static reference =>
            reference is "Gaya.Host" or "Gaya.Packages.Editor");

        Assert.True(offenders.Length == 0, $"Gaya.Sdk must stay free of the host: {string.Join("; ", offenders)}.");
    }

    /// <summary>
    /// The document, source, workspace, language server and debug adapter contracts are in the SDK namespace, and
    /// their public signatures mention no type of an assembly outside Gaya, the framework and logging. The document
    /// and workspace contracts sit in the attributes assembly, so the editor core can use them without Guinevere.
    /// </summary>
    [Fact]
    public void EditorServiceContractsLiveInTheSdkAndUseOnlyNeutralTypes()
    {
        Type[] contracts =
        [
            typeof(IWorkspaceDocument), typeof(IWorkspaceDocumentKind), typeof(INavigableDocument),
            typeof(DocumentOpenContext), typeof(IDocumentHistory), typeof(DocumentSaveResult), typeof(ISourceOpener),
            typeof(IWorkspaceContext), typeof(IWorkspaceContextWriter), typeof(LanguageServerDefinition),
            typeof(ILanguageServerCatalog), typeof(ILanguageServerConnection), typeof(DebugAdapterDefinition),
            typeof(IDebugAdapterCatalog), typeof(ProcessLaunch), typeof(IWorkspaceTreeProvider),
            typeof(WorkspaceTreeContext), typeof(WorkspaceTreeNode), typeof(LanguageServerDocument),
            typeof(IWorkspaceKind), typeof(IWorkspaceOpener), typeof(WorkspaceOpenRequest),
            typeof(WorkspaceTask), typeof(ITaskProvider), typeof(ITaskCatalog),
        ];

        var offenders = contracts
            .SelectMany(static contract => contract.GetMembers(BindingFlags.Public | BindingFlags.Instance
                    | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .SelectMany(MemberTypes)
                .Append(contract))
            .Select(static type => type.Assembly.GetName().Name)
            .Where(static name => name is not ("Gaya.Sdk" or "Gaya.Attributes" or "System.Private.CoreLib"
                or "System.Runtime" or "System.Text.Json" or "Microsoft.Extensions.Logging.Abstractions"))
            .Distinct()
            .ToArray();

        Assert.True(offenders.Length == 0, $"Editor contracts use types of: {string.Join(", ", offenders)}.");
        Assert.All(contracts, static contract => Assert.Equal("Gaya.Sdk", contract.Namespace));
    }

    /// <summary>The editor core keeps no reference to the SDK, which brings in the GUI toolkit.</summary>
    [Fact]
    public void DocumentAndWorkspaceContractsNeedNoGuiToolkit()
    {
        foreach (var contract in new[] { typeof(IWorkspaceDocument), typeof(ISourceOpener), typeof(IWorkspaceContext) })
        {
            var offenders = AssemblyClosure.Offenders(contract.Assembly, static reference =>
                reference.StartsWith("Guinevere", StringComparison.Ordinal) || reference == "SkiaSharp");

            Assert.True(offenders.Length == 0, $"{contract.Name} reaches {string.Join("; ", offenders)}.");
        }
    }

    static IEnumerable<Type> MemberTypes(MemberInfo member) => member switch
    {
        MethodBase method => method.GetParameters().Select(static parameter => parameter.ParameterType)
            .Concat(method is MethodInfo info ? [info.ReturnType] : []),
        PropertyInfo property => [property.PropertyType],
        EventInfo @event => @event.EventHandlerType is { } handler ? [handler] : [],
        _ => [],
    };

    /// <summary>No project under <c>Gaya/</c> references a Turian project or package.</summary>
    [Fact]
    public void GayaProjectsReferenceNoTurianProjectOrPackage()
    {
        var offenders = new List<string>();

        foreach (var project in EnumerateGayaFiles("*.csproj"))
        {
            var document = XDocument.Load(project);
            var references = document.Descendants()
                .Where(static element => element.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(static element => element.Attribute("Include")?.Value ?? string.Empty)
                .Where(static include => include.Contains("Turian", StringComparison.OrdinalIgnoreCase));

            offenders.AddRange(references.Select(include => $"{Path.GetFileName(project)} → {include}"));
        }

        Assert.True(offenders.Count == 0,
            $"Gaya projects reference Turian: {string.Join("; ", offenders)}.");
    }

    /// <summary>No source file under <c>Gaya/</c> names a Turian namespace, type or config path.</summary>
    [Fact]
    public void GayaSourcesNameNoTurianNamespaceOrPath()
    {
        // Word-boundary so that unrelated words containing the token cannot trip the check.
        var turianToken = new Regex(@"\bTurian\b|\bturian\b", RegexOptions.Compiled);
        var offenders = new List<string>();

        foreach (var source in EnumerateGayaFiles("*.cs").Where(static path => !IsThisGuard(path)))
        {
            var lines = File.ReadAllLines(source);
            for (var i = 0; i < lines.Length; i++)
            {
                if (turianToken.IsMatch(lines[i]))
                {
                    offenders.Add($"{Path.GetFileName(source)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            $"Gaya sources name Turian:{Environment.NewLine}{string.Join(Environment.NewLine, offenders)}");
    }

    /// <summary>The guard itself is the one source that has to spell the token it searches for.</summary>
    static bool IsThisGuard(string path) =>
        string.Equals(Path.GetFileName(path), $"{nameof(GayaBoundaryTests)}.cs", StringComparison.Ordinal);

    static IEnumerable<string> EnumerateGayaFiles(string pattern)
    {
        return Directory.EnumerateFiles(GayaRoot(), pattern, SearchOption.AllDirectories)
            .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                                      StringComparison.Ordinal)
                                  && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                                      StringComparison.Ordinal));
    }

    /// <summary>Walks up from the test binaries to the directory holding the Gaya solution file.</summary>
    static string GayaRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Gaya.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.SkipWhen(directory is null, "Test binaries are outside the Gaya source tree; source scan not applicable.");
        return directory.FullName;
    }
}
