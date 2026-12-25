namespace Gaya.Ai;

public sealed partial class ChatService
{
    // An agent finishes writing a little after the answer ended here.
    static readonly TimeSpan HistorySlack = TimeSpan.FromMinutes(1);

    readonly List<ChatThread> found = [];
    readonly HashSet<string> forgotten = new(StringComparer.Ordinal);
    string? historyError;

    /// <summary>
    /// The conversations of a folder that only the agents know, newest first: held in a terminal or another editor.
    /// </summary>
    /// <param name="folder">The folder.</param>
    public IReadOnlyList<ChatThread> History(string? folder) =>
    [
        .. found.Where(t => WorkspacePaths.Comparer.Equals(t.WorkingDirectory, folder))
            .OrderByDescending(static t => t.Updated),
    ];

    ChatThread? Own(string providerId, string? sessionId) =>
        threads.Find(t => t.ProviderId == providerId && t.SessionId == sessionId);

    /// <summary>Makes a conversation of an agent one of the studio's, which then stores it too.</summary>
    void Keep(ChatThread thread)
    {
        if (found.Remove(thread))
        {
            threads.Add(thread);
        }
    }

    async Task ListHistoryAsync(ProviderState state, string folder)
    {
        if (state.Provider.History is not { } history)
        {
            return;
        }

        try
        {
            var chats = await history.ListAsync(folder).ConfigureAwait(false);
            Post(() =>
            {
                state.HistoryError = null;
                Take(state.Provider.Id, folder, chats);
            });
        }
        catch (Exception ex)
        {
            // Like the look at the agent: whatever goes wrong is shown.
            Post(() => state.HistoryError = ex.Message);
        }
    }

    // The ones the studio has are only told that there is more; the others are listed until the agent drops them.
    void Take(string providerId, string folder, IReadOnlyList<StoredChat> chats)
    {
        var known = found.Where(t => t.ProviderId == providerId
            && WorkspacePaths.Comparer.Equals(t.WorkingDirectory, folder)).ToList();
        foreach (var chat in chats.Where(c => !forgotten.Contains(c.SessionId)))
        {
            if (Own(providerId, chat.SessionId) is { } own)
            {
                Continued(own, chat);
            }
            else if (known.Find(t => t.SessionId == chat.SessionId) is { } listed)
            {
                known.Remove(listed);
                Continued(listed, chat);
                listed.Title = chat.Title;
            }
            else
            {
                found.Add(new ChatThread(Guid.NewGuid(), providerId, folder)
                {
                    Title = chat.Title,
                    Created = chat.Updated,
                    Updated = chat.Updated,
                    SessionId = chat.SessionId,
                    FromAgent = true,
                });
            }
        }

        found.RemoveAll(t => known.Contains(t) && t != shown);
    }

    void Continued(ChatThread thread, StoredChat chat)
    {
        if (runs.ContainsKey(thread) || chat.Updated <= thread.Updated + HistorySlack)
        {
            return;
        }

        thread.ContinuedElsewhere = true;
        thread.Updated = chat.Updated;
        if (thread.IsLoaded)
        {
            ReadHistory(thread);
        }
    }

    /// <summary>Reads a conversation from its agent; what the studio has stays when the agent has no more.</summary>
    void ReadHistory(ChatThread thread)
    {
        thread.ContinuedElsewhere = false;
        if (thread is not { Reading: false, SessionId: { } sessionId }
            || Provider(thread.ProviderId)?.Provider.History is not { } history)
        {
            return;
        }

        thread.Reading = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var entries = await history.ReadAsync(thread.WorkingDirectory, sessionId).ConfigureAwait(false);
                Post(() => Fill(thread, entries));
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    thread.Reading = false;
                    thread.EntryList.Add(new NoticeEntry(ex.Message, true));
                });
            }
        });
    }

    void Fill(ChatThread thread, IReadOnlyList<ChatEntry> entries)
    {
        thread.Reading = false;
        if (thread.FromAgent && !thread.HistoryRead)
        {
            // Messages sent while it was read stay at the end.
            thread.EntryList.InsertRange(0, entries);
            thread.HistoryRead = true;
        }
        else if (!runs.ContainsKey(thread) && Messages(entries) > Messages(thread.EntryList))
        {
            thread.EntryList.Clear();
            thread.EntryList.AddRange(entries);
        }
        else
        {
            return;
        }

        dirty.TryAdd(thread, time.GetUtcNow());

        static int Messages(IEnumerable<ChatEntry> all) => all.Count(static e => e is UserEntry);
    }

    /// <summary>Removes what the agent keeps, once its program let go of the files.</summary>
    void Forget(ChatThread thread)
    {
        found.Remove(thread);
        if (thread.SessionId is not { } sessionId
            || Provider(thread.ProviderId)?.Provider.History is not { } history)
        {
            return;
        }

        forgotten.Add(sessionId);
        Task[] before = [.. closing];
        closing.Add(Task.Run(async () =>
        {
            try
            {
                await Task.WhenAll(before).ConfigureAwait(false);
                await history.DeleteAsync(thread.WorkingDirectory, sessionId).ConfigureAwait(false);
                Post(() => historyError = null);
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    historyError = $"The agent still has the deleted chat: {ex.Message}";
                    forgotten.Remove(sessionId);
                });
            }
        }));
    }
}
