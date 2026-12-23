using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace Gaya.TextEditor;

/// <summary>Provides local diagnostics and document-aware editing features.</summary>
sealed partial class LocalLanguageProvider(string language) : IDiagnosticsProvider, IFoldingProvider,
    ICompletionProvider, IHoverProvider
{
    /// <inheritdoc />
    public Task<IReadOnlyList<TextDiagnostic>> GetDiagnosticsAsync(TextSnapshot snapshot, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var text = snapshot.Buffer.Text;
        try
        {
            if (language == "json")
            {
                ParseJson(text, cancellation);
            }
            else if (language == "xml")
            {
                ParseXml(text, cancellation);
            }
        }
        catch (JsonException error)
        {
            return Task.FromResult<IReadOnlyList<TextDiagnostic>>([JsonDiagnostic(text, error)]);
        }
        catch (XmlException error)
        {
            return Task.FromResult<IReadOnlyList<TextDiagnostic>>([XmlDiagnostic(text, error)]);
        }

        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<TextDiagnostic>>([]);
    }

    static void ParseJson(string text, CancellationToken cancellation)
    {
        // Settings and task files, which are often named .json, allow comments and trailing commas.
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text), new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });
        if (!reader.Read())
        {
            throw new JsonException("Expected a JSON value.");
        }
        do
        {
            cancellation.ThrowIfCancellationRequested();
        }
        while (reader.Read());
    }

    static void ParseXml(string text, CancellationToken cancellation)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        while (reader.Read())
        {
            cancellation.ThrowIfCancellationRequested();
        }
    }

    static TextDiagnostic JsonDiagnostic(string text, JsonException error)
    {
        var line = (int)(error.LineNumber ?? 0);
        var start = LineOffset(text, line);
        var end = text.IndexOf('\n', start);
        var lineText = text[start..(end < 0 ? text.Length : end)];
        var bytes = Encoding.UTF8.GetBytes(lineText);
        var count = Math.Min((int)(error.BytePositionInLine ?? 0), bytes.Length);
        return new(start + Encoding.UTF8.GetCharCount(bytes.AsSpan(0, count)), 0, DiagnosticSeverity.Error, error.Message);
    }

    static TextDiagnostic XmlDiagnostic(string text, XmlException error)
    {
        var start = LineOffset(text, Math.Max(0, error.LineNumber - 1));
        var end = text.IndexOf('\n', start);
        var offset = Math.Min(start + Math.Max(0, error.LinePosition - 1), end < 0 ? text.Length : end);
        return new(offset, 0, DiagnosticSeverity.Error, error.Message);
    }

    /// <inheritdoc />
    public Task<CompletionList?> GetCompletionsAsync(TextSnapshot snapshot, int offset, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var text = snapshot.Buffer.Text;
        offset = Math.Clamp(offset, 0, text.Length);
        var start = offset;
        while (start > 0 && IsCompletionCharacter(text[start - 1]))
        {
            start--;
        }

        var prefix = text[start..offset];
        var candidates = CompletionCandidates(text, cancellation);
        var items = candidates.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(value => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(value => new CompletionItem(value, Detail: language == "markdown" ? "Heading link" : "Document symbol"))
            .Take(100).ToArray();
        cancellation.ThrowIfCancellationRequested();
        return Task.FromResult(items.Length == 0 ? null : new CompletionList(start, items));
    }

    static bool IsCompletionCharacter(char value) => char.IsLetterOrDigit(value) || value is '_' or '-' or '.';

    IEnumerable<string> CompletionCandidates(string text, CancellationToken cancellation) => language switch
    {
        "json" => JsonKeys().Matches(text).Select(static match => match.Groups[1].Value)
            .Concat(["true", "false", "null"]),
        "xml" => XmlNames().Matches(text).Select(static match => match.Groups[1].Value),
        _ => MarkdownHeadings(text, cancellation).Select(static match => Slug(match.Groups[2].Value)),
    };

    /// <inheritdoc />
    public Task<HoverInfo?> GetHoverAsync(TextSnapshot snapshot, int offset, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var text = snapshot.Buffer.Text;
        if (offset < 0 || offset >= text.Length)
        {
            return Task.FromResult<HoverInfo?>(null);
        }

        if (language == "markdown" && MarkdownLinkHover(text, offset, cancellation) is { } linkHover)
        {
            return Task.FromResult<HoverInfo?>(linkHover);
        }

        return Task.FromResult(SymbolHover(text, offset, cancellation));
    }

    static HoverInfo? MarkdownLinkHover(string text, int offset, CancellationToken cancellation)
    {
        foreach (Match link in MarkdownLinks().Matches(text))
        {
            cancellation.ThrowIfCancellationRequested();
            var target = link.Groups[1];
            if (offset < target.Index || offset >= target.Index + target.Length)
            {
                continue;
            }

            var heading = MarkdownHeadings(text, cancellation).FirstOrDefault(match =>
                string.Equals(Slug(match.Groups[2].Value), target.Value, StringComparison.OrdinalIgnoreCase));
            var description = heading is null ? "Heading not found" : $"Heading: {heading.Groups[2].Value.Trim()}";
            return new HoverInfo(target.Index, target.Length, description);
        }
        return null;
    }

    HoverInfo? SymbolHover(string text, int offset, CancellationToken cancellation)
    {
        var symbols = Symbols(text, cancellation);
        foreach (var match in symbols)
        {
            cancellation.ThrowIfCancellationRequested();
            var group = match.Groups[language == "markdown" ? 2 : 1];
            if (offset >= group.Index && offset < group.Index + group.Length)
            {
                var description = SymbolDescription(group.Value);
                return new HoverInfo(group.Index, group.Length, description);
            }
        }

        return null;
    }

    IEnumerable<Match> Symbols(string text, CancellationToken cancellation) => language switch
    {
        "json" => JsonKeys().Matches(text),
        "xml" => XmlNames().Matches(text),
        _ => MarkdownHeadings(text, cancellation),
    };

    string SymbolDescription(string value) => language switch
    {
        "json" => $"JSON property `{value}`",
        "xml" => $"XML element `{value}`",
        _ => $"Heading link: `#{Slug(value)}`",
    };

    /// <inheritdoc />
    public Task<IReadOnlyList<FoldingRange>> GetFoldingRangesAsync(TextSnapshot snapshot, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (language == "json")
        {
            return BracketFoldingProvider.Instance.GetFoldingRangesAsync(snapshot, cancellation);
        }
        if (language == "xml")
        {
            return Task.FromResult(XmlFolds(snapshot, cancellation));
        }

        return Task.FromResult(MarkdownFolds(snapshot, cancellation));
    }

    static IReadOnlyList<FoldingRange> MarkdownFolds(TextSnapshot snapshot, CancellationToken cancellation)
    {
        var text = snapshot.Buffer.Text;
        var ranges = new List<FoldingRange>();
        var stack = new Stack<(int Level, int Line)>();
        foreach (var match in MarkdownHeadings(text, cancellation))
        {
            cancellation.ThrowIfCancellationRequested();
            var line = snapshot.Buffer.LineOf(match.Index);
            var level = match.Groups[1].Length;
            while (stack.TryPeek(out var heading) && heading.Level >= level)
            {
                stack.Pop();
                AddRange(ranges, heading.Line, line - 1);
            }
            stack.Push((level, line));
        }

        while (stack.TryPop(out var remaining))
        {
            AddRange(ranges, remaining.Line, snapshot.Buffer.LineCount - 1);
        }

        return ranges;
    }

    static void AddRange(List<FoldingRange> ranges, int start, int end)
    {
        if (end > start)
        {
            ranges.Add(new FoldingRange(start, end));
        }
    }

    static IReadOnlyList<FoldingRange> XmlFolds(TextSnapshot snapshot, CancellationToken cancellation)
    {
        var ranges = new List<FoldingRange>();
        var stack = new Stack<int>();
        using var reader = XmlReader.Create(new StringReader(snapshot.Buffer.Text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        });
        var position = (IXmlLineInfo)reader;
        try
        {
            while (reader.Read())
            {
                cancellation.ThrowIfCancellationRequested();
                if (reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement)
                {
                    stack.Push(position.LineNumber - 1);
                }
                else if (reader.NodeType == XmlNodeType.EndElement && stack.TryPop(out var start))
                {
                    AddRange(ranges, start, position.LineNumber - 1);
                }
            }
        }
        catch (XmlException)
        {
            // Completed elements still provide useful folds while a trailing element is being typed.
        }
        return ranges;
    }

    static int LineOffset(string text, int line)
    {
        var offset = 0;
        while (line-- > 0 && offset < text.Length)
        {
            var next = text.IndexOf('\n', offset);
            offset = next < 0 ? text.Length : next + 1;
        }

        return offset;
    }

    static IReadOnlyList<Match> MarkdownHeadings(string text, CancellationToken cancellation)
    {
        var headings = new List<Match>();
        var tokens = new List<SyntaxToken>();
        var state = 0;
        for (var offset = 0; offset < text.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var end = text.IndexOf('\n', offset);
            if (end < 0)
            {
                end = text.Length;
            }
            var line = text.AsSpan(offset, end - offset).TrimEnd('\r');
            var before = state;
            tokens.Clear();
            state = MarkdownSyntax.Instance.Tokenize(line, state, tokens);
            if (before == 0 && state == 0 && line.TrimStart().StartsWith("#"))
            {
                var match = Headings().Match(text, offset);
                if (match.Success && match.Index == offset)
                {
                    headings.Add(match);
                }
            }
            offset = end + 1;
        }
        return headings;
    }

    static string Slug(string text) => string.Join('-', text.Trim().ToLowerInvariant().Split(' ',
        StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex("\"([^\"\\\\]*(?:\\\\.[^\"\\\\]*)*)\"\\s*:")]
    private static partial Regex JsonKeys();

    [GeneratedRegex("</?([A-Za-z_][\\w:.-]*)")]
    private static partial Regex XmlNames();

    [GeneratedRegex("(?m)^ {0,3}(#{1,6})[ \\t]+([^\\r\\n#]+)")]
    private static partial Regex Headings();

    [GeneratedRegex("\\]\\(#([^)]+)\\)")]
    private static partial Regex MarkdownLinks();
}
