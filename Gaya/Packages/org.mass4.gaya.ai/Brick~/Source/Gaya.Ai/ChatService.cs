using System.Collections.Concurrent;

namespace Gaya.Ai;

/// <summary>
/// The conversations and the agents behind them. Every member is used on the UI thread; background work only
/// takes effect in <see cref="Update"/>.
/// </summary>
public sealed partial class ChatService : IDisposable
{
    static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(2);

    readonly AiSettings settings;
    readonly TimeProvider time;
    readonly ChatStore store;
    readonly ConcurrentQueue<Action> posted = new();
    readonly List<ChatThread> threads = [];
    readonly Dictionary<ChatThread, DateTimeOffset> dirty = [];
    readonly ITimer timer;
    ChatThread? shown;
    volatile bool hasWork;
    bool stopping;
    bool disposed;

    /// <summary>Reads the stored conversations in the background; starts no agent.</summary>
    /// <param name="providers">The agents.</param>
    /// <param name="rootDirectory">Where conversations and usage are kept.</param>
    /// <param name="settings">The user's choices; the service records the last ones in it.</param>
    /// <param name="time">The clock; the system's when null.</param>
    public ChatService(IReadOnlyList<IAgentProvider> providers, string rootDirectory, AiSettings settings,
        TimeProvider? time = null)
    {
        this.settings = settings;
        this.time = time ?? TimeProvider.System;
        store = new ChatStore(rootDirectory);
        Usage = new UsageLedger(rootDirectory, this.time);
        SetProviders(providers);

        // Frames are only drawn when asked for, so delayed saves and idle agents need a nudge.
        timer = this.time.CreateTimer(_ =>
        {
            if (hasWork)
            {
                Changed?.Invoke();
            }
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        Loaded = Task.Run(() =>
        {
            var stored = store.ReadAll().ToList();
            Post(() =>
            {
                threads.AddRange(stored.Where(s => threads.All(t => t.Id != s.Id)));
                found.RemoveAll(f => Own(f.ProviderId, f.SessionId) is not null);
            });
        });
    }

    /// <summary>Something waits for <see cref="Update"/>; raised from any thread.</summary>
    public event Action? Changed;

    /// <summary>The service changed the settings, which should now be saved.</summary>
    public event Action? SettingsEdited;

    /// <summary>Completes once the stored conversations were read; <see cref="Update"/> then lists them.</summary>
    public Task Loaded { get; }

    /// <summary>Tokens and cost by day, agent and model.</summary>
    public UsageLedger Usage { get; }

    /// <summary>Why the last save, or the last removal from an agent's own history, failed; else null.</summary>
    public string? StorageError => store.Error ?? historyError;

    /// <summary>The conversations the user works with, newest first.</summary>
    public IReadOnlyList<ChatThread> Active =>
        [.. threads.Where(static t => !t.Settled).OrderByDescending(static t => t.Updated)];

    /// <summary>The conversations the user put away, newest first.</summary>
    public IReadOnlyList<ChatThread> Settled =>
        [.. threads.Where(static t => t.Settled).OrderByDescending(static t => t.Updated)];

    /// <summary>Applies what happened in the background; call once per frame.</summary>
    /// <returns>Whether something changed.</returns>
    public bool Update()
    {
        if (disposed)
        {
            return false;
        }

        var changed = false;
        while (posted.TryDequeue(out var action))
        {
            action();
            changed = true;
        }

        var now = time.GetUtcNow();
        foreach (var thread in dirty.Where(pair => now - pair.Value >= SaveDelay).Select(pair => pair.Key).ToList())
        {
            Save(thread);
        }

        EndIdleSessions(now);
        hasWork = dirty.Count > 0 || runs.Count > 0;
        return changed;
    }

    /// <summary>Starts an empty conversation; no agent runs until the first message.</summary>
    /// <param name="providerId">The agent.</param>
    /// <param name="folder">The folder it works in.</param>
    /// <param name="choices">The choices, or null for the ones last used with the agent.</param>
    /// <returns>The conversation.</returns>
    public ChatThread Create(string providerId, string folder, AgentChoices? choices = null)
    {
        var now = time.GetUtcNow();
        choices = Starting(providerId, choices);
        var thread = new ChatThread(Guid.NewGuid(), providerId, folder)
        {
            Created = now,
            Updated = now,
            Choices = choices,
            IsLoaded = true,
        };
        threads.Add(thread);
        settings.LastProvider = providerId;
        SettingsEdited?.Invoke();
        return thread;
    }

    // The given or last used choices, in the preferred mode where the agent has it and none was chosen.
    AgentChoices Starting(string providerId, AgentChoices? choices)
    {
        choices ??= settings.Choices.GetValueOrDefault(providerId) ?? new();
        return choices with
        {
            Mode = choices.Mode ?? settings.StartingMode(Provider(providerId)?.Catalog)?.Id,
        };
    }

    /// <summary>Marks the conversation the user looks at, reading its history when needed.</summary>
    /// <param name="thread">The conversation, or null when none is visible.</param>
    public void Show(ChatThread? thread)
    {
        shown = thread;
        if (thread is not null)
        {
            Load(thread);
            thread.Unread = false;
        }
    }

    /// <summary>Gives a conversation the user's title, which the agent no longer changes.</summary>
    /// <param name="thread">The conversation.</param>
    /// <param name="title">The title.</param>
    public void Rename(ChatThread thread, string title)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Load(thread);
        Keep(thread);
        thread.Title = title.Trim();
        thread.TitleLocked = true;
        Save(thread);
    }

    /// <summary>Puts a conversation away and ends its agent; the history stays.</summary>
    /// <param name="thread">The conversation.</param>
    public void Settle(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Load(thread);
        Keep(thread);
        Stop(thread);
        thread.QueueList.Clear();
        thread.Settled = true;
        thread.Unread = false;
        Save(thread);
    }

    /// <summary>Stops every answer, drops queued messages and ends all agents.</summary>
    public void StopAll()
    {
        foreach (var thread in runs.Keys.ToList())
        {
            thread.QueueList.Clear();
            Stop(thread);
        }
    }

    /// <summary>Takes a conversation back to the active ones.</summary>
    /// <param name="thread">The conversation.</param>
    public void Reopen(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Load(thread);
        thread.Settled = false;
        thread.Updated = time.GetUtcNow();
        Save(thread);
    }

    /// <summary>Removes a conversation for good: its file here and what the agent itself keeps of it.</summary>
    /// <param name="thread">The conversation.</param>
    public void Delete(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        Stop(thread);
        threads.Remove(thread);
        dirty.Remove(thread);

        // A file that could not be read stays for whoever can read it.
        if (!thread.Unreadable)
        {
            store.Delete(thread.Id);
        }

        Forget(thread);
    }

    /// <summary>Ends all agents and writes what is not yet on disk.</summary>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        // Applies what arrived, without sending queued messages, so the files say how the answers ended.
        stopping = true;
        Update();
        foreach (var thread in runs.Keys.ToList())
        {
            Stop(thread);
        }

        foreach (var thread in dirty.Keys.ToList())
        {
            Save(thread);
        }

        disposed = true;
        timer.Dispose();
        Usage.Save();
        Task.WaitAll([.. closing, store.FlushAsync()], TimeSpan.FromSeconds(10));
    }

    void Load(ChatThread thread)
    {
        if (thread.IsLoaded)
        {
            return;
        }

        thread.IsLoaded = true;
        if (store.ReadEntries(thread.Id) is { } entries)
        {
            thread.EntryList.AddRange(entries);
            if (thread.ContinuedElsewhere || !entries.Any(static e => e is UserEntry))
            {
                ReadHistory(thread);
            }
        }
        else if (thread.FromAgent)
        {
            ReadHistory(thread);
        }
        else
        {
            thread.Unreadable = true;
            thread.EntryList.Add(new NoticeEntry("This conversation's file cannot be read.", true));
        }
    }

    void Touch(ChatThread thread)
    {
        thread.Updated = time.GetUtcNow();
        dirty.TryAdd(thread, thread.Updated);
    }

    void Save(ChatThread thread)
    {
        dirty.Remove(thread);

        // One the user only looked at stays the agent's.
        if (threads.Contains(thread))
        {
            store.Save(thread);
        }

        Usage.Save();
    }

    void Post(Action action)
    {
        posted.Enqueue(action);
        Changed?.Invoke();
    }
}
