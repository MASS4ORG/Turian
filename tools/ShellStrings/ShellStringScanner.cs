using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mass4.ShellStrings;

/// <summary>How an English shell source was declared in the C# code.</summary>
enum ShellStringKind
{
    /// <summary>The first argument of a <c>T(...)</c> call, translated where it is drawn.</summary>
    Translate,

    /// <summary>The first argument of a <c>Localized(...)</c> call, a menu label translated when it is drawn.</summary>
    Localized,

    /// <summary>The argument of the no-op <c>L(...)</c> marker, translated later at its draw site or host seam.</summary>
    Marker,

    /// <summary>An argument of one of the attributes in <see cref="ShellStringScanner.Attributes"/>.</summary>
    Attribute,

    /// <summary>The message template of an Information, Warning, Error or Critical logger call, translated when Output draws it.</summary>
    Log,
}

/// <summary>One English shell source found in a file.</summary>
/// <param name="Text">The source text, which is also its table key.</param>
/// <param name="Kind">How it was declared.</param>
/// <param name="File">The file, relative to the repository root.</param>
/// <param name="Line">The one-based line.</param>
sealed record ShellSource(string Text, ShellStringKind Kind, string File, int Line);

/// <summary>A call or attribute argument that holds shell text the scanner cannot read as one literal.</summary>
/// <param name="File">The file, relative to the repository root.</param>
/// <param name="Line">The one-based line.</param>
/// <param name="Call">The call or attribute that takes the text.</param>
/// <param name="Reason">Why the text cannot be extracted.</param>
sealed record UnextractableSite(string File, int Line, string Call, string Reason);

/// <summary>An attribute argument that carries shell text; attribute arguments cannot call <c>L</c>, so each is listed.</summary>
/// <param name="Attribute">The attribute's name without the <c>Attribute</c> suffix.</param>
/// <param name="Parameter">The constructor parameter or property that holds the text.</param>
/// <param name="Position">The positional index of a constructor parameter, or -1 for a property.</param>
/// <param name="IsPath">Whether the text is a <c>/</c>-separated menu path whose segments are each translated.</param>
sealed record AttributeText(string Attribute, string Parameter, int Position, bool IsPath);

/// <summary>Everything one scan found.</summary>
/// <param name="Sources">Every source with its location, in file order.</param>
/// <param name="Unextractable">Every site whose text is not one literal.</param>
/// <param name="Skipped">Every logger call left out on purpose: Debug and Trace, pass-through messages and non-literal templates.</param>
sealed record ShellScan(IReadOnlyList<ShellSource> Sources, IReadOnlyList<UnextractableSite> Unextractable,
    IReadOnlyList<SkippedLog> Skipped)
{
    /// <summary>The distinct sources, sorted ordinally.</summary>
    public IReadOnlyList<string> Keys { get; } =
        [.. Sources.Select(static source => source.Text).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}

/// <summary>
/// The one scanner of the studio's English shell strings, shared by the export tool and the tests: calls to <c>T</c>,
/// <c>Localized</c> and <c>L</c> with a literal first argument, plus the attributes listed in <see cref="Attributes"/>.
/// </summary>
static class ShellStringScanner
{
    /// <summary>The directories, relative to the repository root, whose C# files are scanned.</summary>
    public static readonly IReadOnlyList<string> Directories =
        ["Turian/Editor", "Turian/Engine", "Turian/Packages", "Gaya/Gaya.Host", "Gaya/Gaya.Packages.Editor",
            "Gaya/Packages/org.mass4.gaya.git/Brick~/Source"];

    /// <summary>
    /// The command line tool's folder: it logs to its own console in its own process, so its messages never reach Output.
    /// </summary>
    public const string ConsoleOnly = "Turian/Editor/CLI/";

    /// <summary>
    /// The attributes that carry shell text. This is the only second form of declaring a string next to the
    /// <c>L</c> marker, because an attribute argument cannot call a method.
    /// </summary>
    public static readonly IReadOnlyList<AttributeText> Attributes =
    [
        new("EditorSetting", "path", 0, IsPath: true),
        new("EditorSetting", "Description", -1, IsPath: false),
        new("CreateAssetMenu", "path", 0, IsPath: true),
        new("ComponentContextMenu", "path", 0, IsPath: true),
        new("EnumLabel", "label", 0, IsPath: false),
    ];

    static readonly IReadOnlyDictionary<string, ShellStringKind> Calls = new Dictionary<string, ShellStringKind>
    {
        ["T"] = ShellStringKind.Translate,
        ["Localized"] = ShellStringKind.Localized,
        ["L"] = ShellStringKind.Marker,
    };

    /// <summary>Finds the repository root: the closest parent of <paramref name="start"/> holding <c>Turian.slnx</c>.</summary>
    /// <param name="start">A directory inside the repository, such as the test binaries'.</param>
    /// <returns>The root, or <c>null</c> when <paramref name="start"/> is outside a checkout.</returns>
    public static string? FindRoot(string start)
    {
        var directory = new DirectoryInfo(start);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Turian.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName;
    }

    /// <summary>
    /// Scans every C# file under <see cref="Directories"/>, leaving out build output. The localization folders hold the
    /// shell's own translation helpers, so only their logger calls count.
    /// </summary>
    /// <param name="root">The repository root.</param>
    /// <returns>The sources and the unextractable sites.</returns>
    public static ShellScan Scan(string root)
    {
        var sources = new List<ShellSource>();
        var unextractable = new List<UnextractableSite>();
        var skipped = new List<SkippedLog>();
        foreach (var path in Directories
                     .SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
                     .Where(static path => !IsExcluded(path))
                     .Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var scan = ScanText(File.ReadAllText(path), relative, shellStrings: !IsLocalization(path),
                logs: !relative.StartsWith(ConsoleOnly, StringComparison.Ordinal));
            sources.AddRange(scan.Sources);
            unextractable.AddRange(scan.Unextractable);
            skipped.AddRange(scan.Skipped);
        }

        return new ShellScan(sources, unextractable, skipped);
    }

    /// <summary>Scans the text of one C# file.</summary>
    /// <param name="text">The C# source.</param>
    /// <param name="file">The name to report for it.</param>
    /// <param name="shellStrings">Whether <c>T</c>, <c>Localized</c>, <c>L</c> and the attributes count.</param>
    /// <param name="logs">Whether logger calls count.</param>
    /// <returns>The sources and the unextractable sites of that file.</returns>
    public static ShellScan ScanText(string text, string file, bool shellStrings = true, bool logs = true)
    {
        var sources = new List<ShellSource>();
        var unextractable = new List<UnextractableSite>();
        var skipped = new List<SkippedLog>();
        var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest));
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax invocation when logs && CalleeName(invocation.Expression) is { } name
                                                                && ShellStringLogScanner.IsLogCall(name):
                    ShellStringLogScanner.Read(invocation, name, file, sources, unextractable, skipped);
                    break;
                case InvocationExpressionSyntax invocation when shellStrings && CalleeName(invocation.Expression) is { } name
                                                                && Calls.TryGetValue(name, out var kind):
                    ReadCall(invocation, name, kind, file, sources, unextractable);
                    break;
                case AttributeSyntax attribute when shellStrings:
                    ReadAttribute(attribute, file, sources, unextractable);
                    break;
            }
        }

        return new ShellScan(sources, unextractable, skipped);
    }

    static bool IsExcluded(string path) => path.Split(Path.DirectorySeparatorChar)
        .Any(static segment => segment is "obj" or "bin");

    static bool IsLocalization(string path) => path.Split(Path.DirectorySeparatorChar)
        .Any(static segment => segment == "Localization");

    static string? CalleeName(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        _ => null,
    };

    static void ReadCall(InvocationExpressionSyntax invocation, string name, ShellStringKind kind, string file,
        List<ShellSource> sources, List<UnextractableSite> unextractable)
    {
        var line = LineOf(invocation);
        if (invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is not { } first)
        {
            unextractable.Add(new UnextractableSite(file, line, $"{name}()", "no argument"));
            return;
        }

        if (IsForwarder(invocation, first))
        {
            return;
        }

        switch (first)
        {
            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                sources.Add(new ShellSource(literal.Token.ValueText, kind, file, line));
                break;
            case InterpolatedStringExpressionSyntax:
                unextractable.Add(new UnextractableSite(file, line, $"{name}(…)", "interpolated string"));
                break;
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression):
                unextractable.Add(new UnextractableSite(file, line, $"{name}(…)", "concatenated string"));
                break;
            case InvocationExpressionSyntax { Expression: var callee } when CalleeName(callee) == "Format":
                unextractable.Add(new UnextractableSite(file, line, $"{name}(…)", "string.Format"));
                break;
            default:
                unextractable.Add(new UnextractableSite(file, line, $"{name}({first})", "not a literal"));
                break;
        }
    }

    // A helper such as `string Hint(string text) => T(text)` passes its own parameter on: its callers declare the string.
    static bool IsForwarder(InvocationExpressionSyntax invocation, ExpressionSyntax first) =>
        first is IdentifierNameSyntax identifier
        && invocation.Ancestors().Any(ancestor => ParametersOf(ancestor)
            .Any(parameter => parameter == identifier.Identifier.ValueText));

    static IEnumerable<string> ParametersOf(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax method => method.ParameterList.Parameters.Select(static parameter => parameter.Identifier.ValueText),
        LocalFunctionStatementSyntax local => local.ParameterList.Parameters.Select(static parameter => parameter.Identifier.ValueText),
        ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters.Select(static parameter => parameter.Identifier.ValueText),
        SimpleLambdaExpressionSyntax lambda => [lambda.Parameter.Identifier.ValueText],
        _ => [],
    };

    static void ReadAttribute(AttributeSyntax attribute, string file, List<ShellSource> sources,
        List<UnextractableSite> unextractable)
    {
        var name = attribute.Name.ToString().Split('.')[^1];
        name = name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
        if (attribute.ArgumentList is not { } list)
        {
            return;
        }

        for (var index = 0; index < list.Arguments.Count; index++)
        {
            var argument = list.Arguments[index];
            var parameter = argument.NameEquals?.Name.Identifier.ValueText ?? argument.NameColon?.Name.Identifier.ValueText;
            var target = Attributes.FirstOrDefault(text => text.Attribute == name
                && (parameter is null ? text.Position == index : text.Parameter == parameter));
            if (target is null)
            {
                continue;
            }

            var line = LineOf(argument);
            if (Literal(argument.Expression) is not { } value)
            {
                unextractable.Add(new UnextractableSite(file, line, $"[{name}({target.Parameter}: …)]", "not a literal"));
                continue;
            }

            var parts = target.IsPath ? value.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [value];
            sources.AddRange(parts.Where(static part => part.Length > 0)
                .Select(part => new ShellSource(part, ShellStringKind.Attribute, file, line)));
        }
    }

    // An attribute argument is a constant, so a literal split over lines with + is still one string.
    static string? Literal(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
        ParenthesizedExpressionSyntax parenthesized => Literal(parenthesized.Expression),
        BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.AddExpression)
                                           && Literal(binary.Left) is { } left && Literal(binary.Right) is { } right => left + right,
        _ => null,
    };

    static int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
