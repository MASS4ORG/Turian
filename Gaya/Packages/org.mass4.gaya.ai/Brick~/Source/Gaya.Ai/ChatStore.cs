namespace Gaya.Ai;

/// <summary>Writes a file so that it holds either the old or the new content.</summary>
static class AtomicFile
{
    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

/// <summary>A conversation's file without its history.</summary>
record ThreadHeader(int Version, Guid Id, string ProviderId, string Title, bool TitleLocked, string WorkingDirectory,
    DateTimeOffset Created, DateTimeOffset Updated, bool Settled, string? SessionId, AgentChoices Choices,
    TokenUsage Usage, long ContextUsed, long ContextSize);

/// <summary>A whole conversation's file.</summary>
sealed record ThreadFile(ThreadHeader Header, List<ChatEntry> Entries);

/// <summary>Keeps one JSON file per conversation; writes happen in order in the background.</summary>
sealed class ChatStore(string root)
{
    const int FormatVersion = 1;
    readonly string folder = Path.Combine(root, "threads");
    readonly Lock gate = new();
    Task writes = Task.CompletedTask;

    /// <summary>What the last failed write said, or null.</summary>
    public string? Error { get; private set; }

    public IEnumerable<ChatThread> ReadAll()
    {
        if (!Directory.Exists(folder))
        {
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (HeaderOf(path) is { } header)
            {
                yield return Thread(header);
            }
        }
    }

    // The header of a conversation file of this format that belongs to its name, or null.
    static ThreadHeader? HeaderOf(string path) =>
        Read(path) is { Header: { Version: FormatVersion } header }
        && Path.GetFileNameWithoutExtension(path) == header.Id.ToString("N") && header.ProviderId is not null
            ? header
            : null;

    static ChatThread Thread(ThreadHeader header) =>
        new(header.Id, header.ProviderId, header.WorkingDirectory ?? string.Empty)
        {
            Title = header.Title ?? string.Empty,
            TitleLocked = header.TitleLocked,
            Created = header.Created,
            Updated = header.Updated,
            Settled = header.Settled,
            SessionId = header.SessionId,
            Choices = header.Choices ?? new(),
            Usage = header.Usage ?? TokenUsage.None,
            ContextUsed = header.ContextUsed,
            ContextSize = header.ContextSize,
        };

    /// <summary>The history of a conversation, or null when its file cannot be read.</summary>
    public List<ChatEntry>? ReadEntries(Guid id) => Read(PathFor(id))?.Entries;

    public void Save(ChatThread thread)
    {
        if (thread.Unreadable || !thread.IsLoaded)
        {
            return;
        }

        var header = new ThreadHeader(FormatVersion, thread.Id, thread.ProviderId, thread.Title, thread.TitleLocked,
            thread.WorkingDirectory, thread.Created, thread.Updated, thread.Settled, thread.SessionId, thread.Choices,
            thread.Usage, thread.ContextUsed, thread.ContextSize);

        // Serialized now, so the file holds one consistent state of the conversation.
        var json = JsonSerializer.Serialize(new ThreadFile(header, thread.EntryList));
        var path = PathFor(thread.Id);
        Queue(() => AtomicFile.Write(path, json));
    }

    public void Delete(Guid id)
    {
        var path = PathFor(id);
        Queue(() =>
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        });
    }

    /// <summary>Waits until everything queued is on disk.</summary>
    public Task FlushAsync()
    {
        lock (gate)
        {
            return writes;
        }
    }

    string PathFor(Guid id) => Path.Combine(folder, $"{id:N}.json");

    void Queue(Action write)
    {
        lock (gate)
        {
            writes = writes.ContinueWith(_ =>
            {
                try
                {
                    write();
                    Error = null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Error = $"The conversation could not be saved: {ex.Message}";
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    static ThreadFile? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var file = JsonSerializer.Deserialize<ThreadFile>(stream);
            return file is { Header: not null, Entries: not null } ? file : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }
}
