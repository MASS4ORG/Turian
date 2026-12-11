using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mass4.ShellStrings;

/// <summary>An <c>ILogger</c> call whose message the scan leaves out of the table on purpose.</summary>
/// <param name="File">The file, relative to the repository root.</param>
/// <param name="Line">The one-based line.</param>
/// <param name="Call">The logging method.</param>
/// <param name="Reason">Why it is left out: <c>debug or trace</c>, <c>pass-through</c> or <c>not a literal</c>.</param>
sealed record SkippedLog(string File, int Line, string Call, string Reason);

/// <summary>
/// Reads the message templates of <c>ILogger</c> calls: the first literal argument of <c>LogInformation</c>,
/// <c>LogWarning</c>, <c>LogError</c>, <c>LogCritical</c> and <c>Log(level, …)</c>, after an optional event id or
/// exception. Output translates them when it draws a line, so only simple named placeholders can be extracted.
/// </summary>
static class ShellStringLogScanner
{
    static readonly IReadOnlySet<string> Extracted = new HashSet<string>(StringComparer.Ordinal)
    {
        "LogInformation", "LogWarning", "LogError", "LogCritical",
    };

    static readonly IReadOnlySet<string> English = new HashSet<string>(StringComparer.Ordinal) { "LogTrace", "LogDebug" };

    /// <summary>Whether a method name is one of the logging calls this scanner reads or skips.</summary>
    /// <param name="name">The called method's name.</param>
    public static bool IsLogCall(string name) => name == "Log" || Extracted.Contains(name) || English.Contains(name);

    /// <summary>Reads one logging call, recording its template, or why it has none.</summary>
    /// <param name="invocation">The call.</param>
    /// <param name="name">The called method's name.</param>
    /// <param name="file">The file's name to report.</param>
    /// <param name="sources">Receives the extracted template.</param>
    /// <param name="unextractable">Receives a template with a format specifier, alignment or escaped braces.</param>
    /// <param name="skipped">Receives a call left out on purpose.</param>
    public static void Read(InvocationExpressionSyntax invocation, string name, string file, List<ShellSource> sources,
        List<UnextractableSite> unextractable, List<SkippedLog> skipped)
    {
        var arguments = invocation.ArgumentList.Arguments;
        var first = name == "Log" ? 1 : 0;
        var line = LineOf(invocation);
        if (name == "Log" && (arguments.Count < 2 || arguments[0].Expression is LiteralExpressionSyntax))
        {
            return;
        }

        if (English.Contains(name) || name == "Log" && IsEnglishLevel(arguments[0].Expression))
        {
            skipped.Add(new SkippedLog(file, line, name, "debug or trace"));
            return;
        }

        var message = Message(arguments, first);
        if (message is null)
        {
            skipped.Add(new SkippedLog(file, line, name, "not a literal"));
            return;
        }

        if (!HasText(message))
        {
            skipped.Add(new SkippedLog(file, line, name, "pass-through"));
        }
        else if (Problem(message) is { } problem)
        {
            unextractable.Add(new UnextractableSite(file, line, $"{name}(\"{message}\")", problem));
        }
        else
        {
            sources.Add(new ShellSource(message, ShellStringKind.Log, file, line));
        }
    }

    // The template among the first arguments, after an optional level, event id and exception; null when none is a literal.
    static string? Message(SeparatedSyntaxList<ArgumentSyntax> arguments, int first)
    {
        for (var index = first; index < Math.Min(arguments.Count, first + 3); index++)
        {
            if (Literal(arguments[index].Expression) is { } text)
            {
                return text;
            }
        }

        return null;
    }

    static bool IsEnglishLevel(ExpressionSyntax level) => level is MemberAccessExpressionSyntax access
        && access.Name.Identifier.ValueText is "Debug" or "Trace";

    // A template with no letters outside its placeholders only forwards a message that is already text.
    static bool HasText(string template)
    {
        var inside = false;
        foreach (var character in template)
        {
            switch (character)
            {
                case '{':
                    inside = true;
                    break;
                case '}':
                    inside = false;
                    break;
                default:
                    if (!inside && char.IsLetter(character))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    /// <summary>Why a template cannot be a table key, or null when it has only simple named placeholders.</summary>
    /// <param name="template">The message template.</param>
    public static string? Problem(string template)
    {
        for (var index = 0; index < template.Length; index++)
        {
            var character = template[index];
            if (character is not ('{' or '}'))
            {
                continue;
            }

            if (index + 1 < template.Length && template[index + 1] == character)
            {
                return "escaped braces";
            }

            var end = character == '{' ? template.IndexOf('}', index) : -1;
            if (end < 0)
            {
                return "unbalanced braces";
            }

            if (PlaceholderProblem(template[(index + 1)..end]) is { } problem)
            {
                return problem;
            }

            index = end;
        }

        return null;
    }

    static string? PlaceholderProblem(string placeholder)
    {
        if (placeholder.Length == 0)
        {
            return "empty placeholder";
        }

        if (placeholder[0] is '@' or '$')
        {
            return "destructuring";
        }

        if (placeholder.Contains(':', StringComparison.Ordinal) || placeholder.Contains(',', StringComparison.Ordinal))
        {
            return "format specifier or alignment";
        }

        return placeholder.All(static character => char.IsAsciiLetterOrDigit(character) || character == '_')
            ? null
            : "placeholder is not a plain name";
    }

    // A template split over lines with + is still one constant string.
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
