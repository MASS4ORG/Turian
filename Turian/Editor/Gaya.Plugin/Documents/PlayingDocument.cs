namespace Gaya.Plugin.Turian;

/// <summary>
/// Remembers which scene tab started the running play session, so that tab's Game panel shows the game while the Game
/// panels of the other tabs say where it is playing. The binding survives tab switches; it only moves when the playing
/// tab itself is closed, to whichever tab becomes active, so the game always has a panel to show it in.
/// </summary>
sealed class PlayingDocument : IDisposable
{
    readonly PlayModeService playMode;
    readonly StudioPlayProcessSession? processPlay;
    readonly IDocumentService documents;
    string? id;
    bool processWasActive;

    /// <summary>Starts following play sessions.</summary>
    /// <param name="playMode">The editor's play session.</param>
    /// <param name="documents">The workbench's documents.</param>
    /// <param name="processPlay">The optional child-process Play session.</param>
    public PlayingDocument(PlayModeService playMode, IDocumentService documents,
        StudioPlayProcessSession? processPlay = null)
    {
        this.playMode = playMode;
        this.documents = documents;
        this.processPlay = processPlay;
        playMode.Starting += OnStarting;
        documents.ActiveChanged += OnActiveChanged;
        documents.Closed += OnClosed;
        if (processPlay is not null)
        {
            processPlay.Starting += OnProcessStarting;
        }
    }

    /// <summary>The title of the tab the session plays in, or null when nothing is playing there.</summary>
    public string? Title => IsActive ? documents.Documents.FirstOrDefault(open => open.Id == id)?.Title : null;

    /// <summary>Whether either Studio Play transport is active.</summary>
    internal bool IsActive => playMode.IsActive || processPlay?.IsActive == true;

    /// <summary>Raised when the playing document binding changes.</summary>
    internal event Action? Changed;

    /// <summary>Whether a session is running in a tab other than <paramref name="documentId"/>.</summary>
    /// <param name="documentId">The document to ask about.</param>
    public bool IsPlayingElsewhere(string documentId) => IsActive && id is not null && id != documentId;

    /// <summary>Whether a session is running in the tab <paramref name="documentId"/>.</summary>
    /// <param name="documentId">The document to ask about.</param>
    public bool IsPlayingIn(string documentId) => IsActive && id == documentId;

    void OnStarting() => id = documents.Active?.Id;

    void OnProcessStarting() => id = processPlay?.PlayingDocumentId;

    /// <summary>
    /// Raises <see cref="Changed"/> when the child session starts or ends. The child reports those from background
    /// threads, so the window calls this on the UI thread each frame instead of subscribing to the child's events.
    /// </summary>
    internal void Tick()
    {
        var active = processPlay?.IsActive == true;
        if (active == processWasActive)
        {
            return;
        }

        processWasActive = active;
        if (!active)
        {
            id = null;
        }
        Changed?.Invoke();
    }

    // Keys held by the game would otherwise stay down while its panel is out of sight.
    void OnActiveChanged(IDocument? document)
    {
        if (IsActive && id is not null && document?.Id != id)
        {
            if (processPlay?.IsActive == true)
            {
                _ = processPlay.ReleaseAllAsync();
            }
            else
            {
                playMode.Input.Clear();
            }
        }
    }

    void OnClosed(IDocument document)
    {
        if (id == document.Id)
        {
            id = documents.Active?.Id;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        playMode.Starting -= OnStarting;
        if (processPlay is not null)
        {
            processPlay.Starting -= OnProcessStarting;
        }
        documents.ActiveChanged -= OnActiveChanged;
        documents.Closed -= OnClosed;
    }
}
