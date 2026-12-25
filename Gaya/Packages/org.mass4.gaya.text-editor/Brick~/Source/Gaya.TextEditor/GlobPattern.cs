using System.Text.RegularExpressions;

namespace Gaya.TextEditor;

/// <summary>A glob (<c>*</c>, <c>**</c>, <c>?</c>, <c>{a,b}</c> and <c>[a-z]</c>, <c>[!a-z]</c>) compiled
/// to match file paths. <c>*</c> and <c>?</c> stay inside one path segment, <c>**</c> crosses any number of them, and a
/// pattern with no <c>/</c> matches the file name alone.</summary>
public sealed class GlobPattern
{
    static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);

    readonly Regex regex;
    readonly bool fileNameOnly;

    GlobPattern(Regex regex, bool fileNameOnly)
    {
        this.regex = regex;
        this.fileNameOnly = fileNameOnly;
    }

    /// <summary>Compiles a glob.</summary>
    /// <param name="pattern">The glob.</param>
    /// <param name="ignoreCase">Whether letters match in either case, as the file system of the platform does.</param>
    /// <returns>The pattern, or null when the glob cannot be compiled.</returns>
    public static GlobPattern? Parse(string pattern, bool ignoreCase)
    {
        var builder = new StringBuilder(@"\A");
        Convert(pattern.Replace('\\', '/'), builder);
        builder.Append(@"\z");
        var options = RegexOptions.CultureInvariant | RegexOptions.Singleline
            | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        try
        {
            return new GlobPattern(new Regex(builder.ToString(), options, Limit), !pattern.Contains('/'));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Whether a path matches; a separator may be <c>/</c> or <c>\</c>.</summary>
    public bool IsMatch(string path)
    {
        var normalized = path.Replace('\\', '/');
        var subject = fileNameOnly ? normalized[(normalized.LastIndexOf('/') + 1)..] : normalized;
        try
        {
            return regex.IsMatch(subject);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    static void Convert(string glob, StringBuilder builder)
    {
        for (var i = 0; i < glob.Length; i++)
        {
            switch (glob[i])
            {
                case '*' when i + 1 < glob.Length && glob[i + 1] == '*':
                    i++;
                    if (i + 1 < glob.Length && glob[i + 1] == '/')
                    {
                        i++;
                        builder.Append("(?:.*/)?");
                    }
                    else
                    {
                        builder.Append(".*");
                    }
                    break;
                case '*':
                    builder.Append("[^/]*");
                    break;
                case '?':
                    builder.Append("[^/]");
                    break;
                case '{' when Closing(glob, i, '{', '}') is var close and >= 0:
                    Alternatives(glob[(i + 1)..close], builder);
                    i = close;
                    break;
                case '[' when ClassEnd(glob, i) is var end and >= 0:
                    Class(glob[(i + 1)..end], builder);
                    i = end;
                    break;
                default:
                    builder.Append(Regex.Escape(glob[i].ToString()));
                    break;
            }
        }
    }

    static void Alternatives(string body, StringBuilder builder)
    {
        builder.Append("(?:");
        var start = 0;
        var depth = 0;
        for (var i = 0; i <= body.Length; i++)
        {
            if (i < body.Length && body[i] == '{')
            {
                depth++;
            }
            else if (i < body.Length && body[i] == '}')
            {
                depth--;
            }
            else if (i == body.Length || (body[i] == ',' && depth == 0))
            {
                Convert(body[start..i], builder);
                if (i < body.Length)
                {
                    builder.Append('|');
                }
                start = i + 1;
            }
        }
        builder.Append(')');
    }

    static void Class(string body, StringBuilder builder)
    {
        var negated = body.Length > 0 && body[0] is '!' or '^';
        var members = negated ? body[1..] : body;
        builder.Append(negated ? "[^/" : "[");
        foreach (var member in members)
        {
            builder.Append(member is '\\' or '[' or ']' or '^' ? "\\" + member : member.ToString());
        }
        builder.Append(']');
    }

    // The index of the brace that closes the one at start, or -1 when it stays open.
    static int Closing(string glob, int start, char open, char close)
    {
        var depth = 0;
        for (var i = start; i < glob.Length; i++)
        {
            if (glob[i] == open)
            {
                depth++;
            }
            else if (glob[i] == close && --depth == 0)
            {
                return i;
            }
        }
        return -1;
    }

    // The index of the bracket that closes the class at start: a ] right after the opening (and its negation) is a
    // member. -1 when the class stays open.
    static int ClassEnd(string glob, int start)
    {
        var first = start + 1;
        if (first < glob.Length && glob[first] is '!' or '^')
        {
            first++;
        }
        return first < glob.Length ? glob.IndexOf(']', first + 1) : -1;
    }
}
