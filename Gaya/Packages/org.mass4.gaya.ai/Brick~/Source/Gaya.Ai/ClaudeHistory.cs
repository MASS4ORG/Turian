using System.Globalization;

namespace Gaya.Ai;

/// <summary>
/// Claude Code's own conversations: one JSON Lines file each, in a folder named after the project. The program has no
/// command that lists them.
/// </summary>
sealed class ClaudeHistory(AgentHost host) : IAgentHistory
{
    // Titles are written again and again, so both ends of a file say what it is about.
    const int EndSize = 64 * 1024;
    const int MostListed = 200;
    const int LongestFolderName = 200;

    // What the program itself puts into the user's mouth: slash commands, their output and background tasks.
    static readonly string[] Machine =
        ["<command-", "<local-command-", "<task-notification", "<system-reminder", "[Request interrupted"];

    public Task<IReadOnlyList<StoredChat>> ListAsync(string folder, CancellationToken cancellation = default) =>
        Guarded<IReadOnlyList<StoredChat>>(() =>
        [
            .. Folders(folder).SelectMany(static f => f.EnumerateFiles("*.jsonl"))
                .Where(static f => IsSession(Path.GetFileNameWithoutExtension(f.Name)))
                .OrderByDescending(static f => f.LastWriteTimeUtc).Take(MostListed)
                .Select(file => Describe(file, folder)).OfType<StoredChat>(),
        ], cancellation);

    public Task<IReadOnlyList<ChatEntry>> ReadAsync(string folder, string sessionId,
        CancellationToken cancellation = default) => Guarded(() =>
        {
            var file = Files(folder, sessionId).FirstOrDefault()
                       ?? throw new AgentException("Claude Code no longer has this conversation.");
            var reader = new HistoryReader();
            var stream = new ClaudeStream { Emit = reader.Add };
            foreach (var line in Lines(file, 0, long.MaxValue))
            {
                cancellation.ThrowIfCancellationRequested();
                if (Message(line) is { } message)
                {
                    Take(message, stream, reader);
                }
            }

            return reader.Finish();
        }, cancellation);

    public Task DeleteAsync(string folder, string sessionId, CancellationToken cancellation = default) =>
        Guarded(() =>
        {
            foreach (var file in Files(folder, sessionId).ToList())
            {
                file.Delete();

                // The work of its helpers is in a folder of the same name.
                var extras = new DirectoryInfo(Path.Combine(file.DirectoryName!, sessionId));
                if (extras.Exists)
                {
                    extras.Delete(recursive: true);
                }
            }

            return true;
        }, cancellation);

    static Task<T> Guarded<T>(Func<T> work, CancellationToken cancellation) => Task.Run(() =>
    {
        try
        {
            return work();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AgentException(ex.Message, ex);
        }
    }, cancellation);

    // The id becomes a path, so it must be nothing but an id.
    static bool IsSession(string id) => Guid.TryParseExact(id, "D", out _);

    // shortcut: a project path over 200 characters is matched by its start, since the program adds a hash of its own;
    // the working folder in the file still tells projects apart.
    IEnumerable<DirectoryInfo> Folders(string folder)
    {
        var home = host.Variable("CLAUDE_CONFIG_DIR") is { Length: > 0 } moved
            ? moved
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var projects = new DirectoryInfo(Path.Combine(home, "projects"));
        var name = string.Concat(folder.Select(static c => char.IsAsciiLetterOrDigit(c) ? c : '-'));
        return !projects.Exists ? []
            : name.Length > LongestFolderName
                ? projects.EnumerateDirectories(name[..LongestFolderName] + "*")
                : projects.EnumerateDirectories(name);
    }

    IEnumerable<FileInfo> Files(string folder, string sessionId) => !IsSession(sessionId) ? []
        : Folders(folder).Select(f => new FileInfo(Path.Combine(f.FullName, sessionId + ".jsonl")))
            .Where(static f => f.Exists);

    static StoredChat? Describe(FileInfo file, string folder)
    {
        string? named = null, guessed = null, first = null, last = null;
        var tail = Math.Max(EndSize, file.Length - EndSize);
        foreach (var line in Lines(file, 0, EndSize).Concat(Lines(file, tail, long.MaxValue)))
        {
            if (Json.Parse(line) is not { } entry)
            {
                continue;
            }

            if (entry.Str("cwd") is { } cwd && first is null && !WorkspacePaths.Comparer.Equals(cwd, folder))
            {
                return null;
            }

            named = entry.Str("customTitle") ?? named;
            guessed = entry.Str("aiTitle") ?? guessed;
            last = entry.Str("lastPrompt") ?? last;
            first ??= entry.Str("type") == "user" ? Prompt(entry) : null;
        }

        return (named ?? guessed ?? first ?? last) is { } title && HistoryReader.TitleOf(title) is { Length: > 0 } shown
            ? new(Path.GetFileNameWithoutExtension(file.Name), shown, file.LastWriteTimeUtc)
            : null;
    }

    // The whole lines that start within a part of a file; a running program may still append to it.
    static IEnumerable<string> Lines(FileInfo file, long from, long to)
    {
        if (from > file.Length)
        {
            yield break;
        }

        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        stream.Position = from;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        if (from > 0)
        {
            reader.ReadLine();
        }

        var position = from;
        while (position < to && reader.ReadLine() is { } line)
        {
            position += line.Length + 1;
            yield return line;
        }
    }

    // Most of a file is the program's own bookkeeping, so a line is only parsed when it can be a message.
    static JsonObject? Message(string line) =>
        (line.Contains("\"type\":\"user\"", StringComparison.Ordinal)
         || line.Contains("\"type\":\"assistant\"", StringComparison.Ordinal)
         || line.Contains("\"compact_boundary\"", StringComparison.Ordinal))
        && Json.Parse(line) is { } message && !message.Flag("isSidechain")
            ? message
            : null;

    // shortcut: takes the file in order, so an answer the user went back from is shown too; follow parentUuid if that
    // confuses.
    static void Take(JsonObject message, ClaudeStream stream, HistoryReader reader)
    {
        if (message.Str("type") == "user" && Prompt(message) is { } prompt)
        {
            DateTimeOffset.TryParse(message.Str("timestamp"), CultureInfo.InvariantCulture, out var at);
            reader.User(prompt, at);
        }
        else
        {
            stream.Handle(message);
        }
    }

    // What the user typed, or null for tool results and what the program says in the user's name.
    static string? Prompt(JsonObject message)
    {
        if (message.Flag("isMeta") || message.Flag("isCompactSummary") || message.Flag("isSidechain"))
        {
            return null;
        }

        var body = message.Obj("message");
        var text = body.Str("content") ?? string.Join('\n', body.Items("content")
            .Where(static b => b.Str("type") == "text").Select(static b => b.Text("text")));
        return text.Length == 0 || Machine.Any(m => text.TrimStart().StartsWith(m, StringComparison.Ordinal))
            ? null
            : text;
    }
}
