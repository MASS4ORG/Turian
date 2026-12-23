namespace Gaya.TextEditor;

/// <summary>What a search found in one file.</summary>
/// <param name="Path">The absolute path.</param>
/// <param name="Count">The number of matches.</param>
/// <param name="Excerpts">The lines around the matches.</param>
sealed record FileMatches(string Path, int Count, IReadOnlyList<LineExcerpt> Excerpts);

/// <summary>What a search found.</summary>
/// <param name="Files">The files with a match, sorted by path.</param>
/// <param name="IsCut">Whether the search stopped at the most matches it reports.</param>
/// <param name="Error">Why nothing or not everything was searched, or null.</param>
sealed record SearchResult(IReadOnlyList<FileMatches> Files, bool IsCut = false, string? Error = null);

/// <summary>Looks for text in the files of a folder, off the UI thread.</summary>
/// <param name="files">Lists the files worth searching, or null to walk the folder.</param>
sealed class FileSearch(IWorkspaceFiles? files)
{
    const int MaxBytes = 8 * 1024 * 1024;
    const int BinaryProbe = 8_000;

    // Folders of tools and build results, for a folder no source control knows.
    static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".vs", ".idea", "node_modules", "bin", "obj",
    };

    /// <summary>Searches a folder.</summary>
    /// <param name="query">What to look for.</param>
    /// <param name="root">The absolute path of the folder.</param>
    /// <param name="open">The text of the open files, which may not be saved yet, by path.</param>
    /// <param name="limit">The number of matches after which the search stops.</param>
    /// <param name="cancellation">Stops the search.</param>
    public async Task<SearchResult> RunAsync(SearchQuery query, string root,
        IReadOnlyDictionary<string, ITextBuffer> open, int limit, CancellationToken cancellation)
    {
        SearchFilter filter;
        try
        {
            filter = new SearchFilter(query.Include, query.Exclude);
        }
        catch (ArgumentException exception)
        {
            return new SearchResult([], Error: exception.Message);
        }

        // An invalid pattern fails here once instead of in every file.
        if (Find(query, new StringTextBuffer()).Error is { } invalid)
        {
            return new SearchResult([], Error: invalid);
        }

        var candidates = (await ListAsync(root, cancellation).ConfigureAwait(false))
            .Where(path => filter.Accepts(Path.GetRelativePath(root, path)));
        var found = new System.Collections.Concurrent.ConcurrentBag<FileMatches>();
        var (total, isCut) = (0, false);
        string? error = null;
        var options = new ParallelOptions
        {
            CancellationToken = cancellation,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1),
        };
        Parallel.ForEach(candidates, options, (path, loop) =>
        {
            if (Volatile.Read(ref total) >= limit)
            {
                isCut = true;
                loop.Stop();
                return;
            }

            if ((open.GetValueOrDefault(path) ?? Read(path)) is not { } buffer)
            {
                return;
            }

            var (matches, problem) = Find(query, buffer);
            if (problem is not null)
            {
                error = problem;
            }

            if (matches.Count > 0)
            {
                Interlocked.Add(ref total, matches.Count);
                found.Add(new FileMatches(path, matches.Count, SearchExcerpts.Around(buffer, matches)));
            }
        });

        return new SearchResult([.. found.OrderBy(static file => file.Path, StringComparer.OrdinalIgnoreCase)], isCut,
            error);
    }

    static (IReadOnlyList<FindMatch> Matches, string? Error) Find(SearchQuery query, ITextBuffer buffer)
    {
        var find = new FindState();
        query.CopyTo(find);
        var matches = find.Matches(new TextDocument(buffer));
        return (matches, find.Error);
    }

    async Task<IEnumerable<string>> ListAsync(string root, CancellationToken cancellation)
    {
        var listed = files is null ? null : await files.ListAsync(root, cancellation).ConfigureAwait(false);

        // A nested repository is listed as its folder.
        return listed?.SelectMany(static path => Directory.Exists(path) ? Walk(path) : [path]) ?? Walk(root);
    }

    static IEnumerable<string> Walk(string folder)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var pending = new Stack<string>([folder]);
        while (pending.TryPop(out var current))
        {
            foreach (var file in Directory.EnumerateFiles(current, "*", options))
            {
                yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(current, "*", options)
                         .Where(static child => !Skipped.Contains(Path.GetFileName(child))))
            {
                pending.Push(child);
            }
        }
    }

    // Null for a file that is gone, unreadable, huge or not text.
    static StringTextBuffer? Read(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists: true, Length: <= MaxBytes })
            {
                return null;
            }

            var text = TextFile.Decode(File.ReadAllBytes(path)).Text;
            return text.AsSpan(0, Math.Min(text.Length, BinaryProbe)).Contains('\0') ? null : new StringTextBuffer(text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Works out which lines of a file a search shows and on which row each one is.</summary>
static class SearchExcerpts
{
    const int Context = 2;

    /// <summary>The lines of the matches and a few around them; touching runs become one.</summary>
    public static IReadOnlyList<LineExcerpt> Around(ITextBuffer buffer, IReadOnlyList<FindMatch> matches)
    {
        var excerpts = new List<LineExcerpt>();
        foreach (var match in matches)
        {
            var first = Math.Max(0, buffer.LineOf(match.Start) - Context);
            var last = Math.Min(buffer.LineCount - 1, buffer.LineOf(match.End) + Context);
            if (excerpts.Count > 0 && first <= excerpts[^1].Last + 1)
            {
                excerpts[^1] = excerpts[^1] with { Last = Math.Max(excerpts[^1].Last, last) };
            }
            else
            {
                excerpts.Add(new LineExcerpt(first, last));
            }
        }

        return excerpts;
    }

    /// <summary>The number of lines shown.</summary>
    public static int Rows(IReadOnlyList<LineExcerpt> excerpts) =>
        excerpts.Sum(static excerpt => excerpt.Last - excerpt.First + 1);

    /// <summary>The row a shown line is on, or the one it would be on.</summary>
    public static int RowOf(IReadOnlyList<LineExcerpt> excerpts, int line) => excerpts
        .TakeWhile(excerpt => excerpt.First <= line)
        .Sum(excerpt => Math.Min(line, excerpt.Last + 1) - excerpt.First);
}
