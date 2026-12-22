using System.Text;
using System.Text.RegularExpressions;

namespace Gaya.Host;

/// <summary>Which variable syntax a task file uses.</summary>
public enum TaskVariableDialect
{
    /// <summary>Gaya's own and Visual Studio Code's <c>${name}</c> and <c>${env:NAME}</c>.</summary>
    Braced,

    /// <summary>Zed's <c>$ZED_NAME</c>; every other <c>$name</c> belongs to the shell and is left alone.</summary>
    Zed,
}

/// <summary>
/// Replaces the variables of a task file's text. Only the variables that do not depend on an open editor are supported;
/// any other one is an error, never an empty string, so a task cannot run with a path it did not mean.
/// </summary>
public static partial class TaskVariables
{
    const string ZedRoot = "ZED_WORKTREE_ROOT";

    /// <summary>Replaces the variables in a text.</summary>
    /// <param name="text">The text from the task file.</param>
    /// <param name="root">The workspace root the variables describe.</param>
    /// <param name="dialect">The syntax the file uses.</param>
    /// <param name="error">What is wrong when a variable cannot be replaced; null otherwise.</param>
    /// <returns>The text with its variables replaced, or the text unchanged when it holds an unsupported one.</returns>
    public static string Expand(string text, string root, TaskVariableDialect dialect, out string? error)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(root);

        return dialect == TaskVariableDialect.Zed ? ExpandZed(text, root, out error) : ExpandBraced(text, root, out error);
    }

    static string ExpandBraced(string text, string root, out string? error)
    {
        error = null;
        var builder = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var start = text.IndexOf("${", index, StringComparison.Ordinal);
            if (start < 0)
            {
                builder.Append(text, index, text.Length - index);
                break;
            }

            var end = text.IndexOf('}', start + 2);
            if (end < 0)
            {
                error = $"The variable at \"{text[start..]}\" has no closing brace.";
                return text;
            }

            builder.Append(text, index, start - index);
            var name = text[(start + 2)..end];
            if (BracedValue(name, root) is not { } value)
            {
                error = $"The variable ${{{name}}} is not supported.";
                return text;
            }

            builder.Append(value);
            index = end + 1;
        }

        return builder.ToString();
    }

    static string? BracedValue(string name, string root) => name switch
    {
        "workspaceFolder" or "workspaceRoot" or "cwd" => root,
        "workspaceFolderBasename" => Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
        "userHome" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "pathSeparator" or "/" => Path.DirectorySeparatorChar.ToString(),
        _ when name.StartsWith("env:", StringComparison.Ordinal) && name.Length > 4 =>
            Environment.GetEnvironmentVariable(name[4..]) ?? string.Empty,
        _ => null,
    };

    static string ExpandZed(string text, string root, out string? error)
    {
        string? failure = null;
        var result = ZedVariable().Replace(text, match =>
        {
            var name = match.Groups["braced"].Success ? match.Groups["braced"].Value : match.Groups["bare"].Value;
            if (!name.StartsWith("ZED_", StringComparison.Ordinal))
            {
                return match.Value;
            }

            if (name == ZedRoot)
            {
                return root;
            }

            failure ??= $"The variable ${name} is not supported.";
            return match.Value;
        });
        error = failure;
        return failure is null ? result : text;
    }

    [GeneratedRegex(@"\$(?:\{(?<braced>[A-Za-z_][A-Za-z0-9_]*)(?::[^}]*)?\}|(?<bare>[A-Za-z_][A-Za-z0-9_]*))")]
    private static partial Regex ZedVariable();
}
