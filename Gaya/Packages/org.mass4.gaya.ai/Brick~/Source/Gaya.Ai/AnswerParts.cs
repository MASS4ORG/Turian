using System.Text.RegularExpressions;

namespace Gaya.Ai;

/// <summary>A run of an answer: Markdown text, or the content of a fenced code block.</summary>
readonly record struct AnswerPart(bool IsCode, string Text, string Language);

/// <summary>Cuts an answer at its code fences, so each code block gets its own copy button.</summary>
static partial class AnswerParts
{
    /// <summary>The parts in order; a fence still open while the answer streams ends the last code part.</summary>
    public static IReadOnlyList<AnswerPart> Split(string answer, Func<string, bool> isFile)
    {
        List<AnswerPart> parts = [];
        var buffer = new StringBuilder();
        string? fence = null;
        var language = string.Empty;
        foreach (var line in answer.ReplaceLineEndings("\n").Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (fence is null && Fence().Match(trimmed) is { Success: true } open)
            {
                Flush(false);
                (fence, language) = (open.Groups["mark"].Value, open.Groups["language"].Value);
            }
            else if (fence is not null && Closes(trimmed, fence))
            {
                Flush(true);
                fence = null;
            }
            else
            {
                buffer.Append(fence is null ? Linkify(line, isFile) : line).Append('\n');
            }
        }

        Flush(fence is not null);
        return parts;

        void Flush(bool code)
        {
            var text = buffer.ToString().Trim('\n');
            buffer.Clear();
            if (text.Length > 0 || code)
            {
                parts.Add(new(code, text, code ? language : string.Empty));
            }
        }
    }

    // A line of nothing but the fence's character, at least as long as the fence.
    static bool Closes(string line, string fence) => line.StartsWith(fence, StringComparison.Ordinal)
        && line.TrimEnd().AsSpan().IndexOfAnyExcept(fence[0]) < 0;

    /// <summary>Turns <c>`path:line`</c> spans that name an existing file into links.</summary>
    static string Linkify(string line, Func<string, bool> isFile) => line.Contains('`')
        ? CodeSpan().Replace(line, match =>
        {
            var path = match.Groups["path"].Value;
            return isFile(path) ? $"[{match.Value}]({path})" : match.Value;
        })
        : line;

    [GeneratedRegex(@"^(?<mark>`{3,}|~{3,})\s*(?<language>[^\s`]*)")]
    private static partial Regex Fence();

    [GeneratedRegex(@"(?<![\[`])`(?<path>[^`\s()\[\]]+)`(?![\]`])")]
    private static partial Regex CodeSpan();
}
