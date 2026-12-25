namespace Gaya.TextEditor;

/// <summary>
/// One file of a search. Its text is opened when it first shows, or taken from the editor another tab has of the file,
/// so that both show the same unsaved text.
/// </summary>
/// <param name="search">The search the file belongs to.</param>
/// <param name="found">What was found in it.</param>
sealed class SearchFile(SearchDocument search, FileMatches found) : IDisposable
{
    TextWorkspaceDocument? source;
    bool ownsSource;
    bool refresh;
    bool reloaded;

    /// <summary>The absolute path.</summary>
    public string Path => found.Path;

    /// <summary>Whether only the header shows.</summary>
    public bool IsCollapsed { get; set; }

    /// <summary>The editor of the file's text, or null until it first shows.</summary>
    public TextEditorState? State { get; private set; }

    /// <summary>The document that saves the file, or null until its text first shows.</summary>
    public TextWorkspaceDocument? Source => source;

    /// <summary>Why the file could not be opened or saved, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Whether the file has unsaved edits.</summary>
    public bool IsDirty => source is { IsDisposed: false, IsDirty: true };

    /// <summary>Whether closing the search would lose edits, because no other tab holds them.</summary>
    public bool KeepsEdits => ownsSource && IsDirty;

    /// <summary>The number of matches in the text as it is now.</summary>
    public int Count => State is null ? found.Count : Matches.Count;

    /// <summary>The matches in the opened text.</summary>
    public IReadOnlyList<FindMatch> Matches => State?.Find.Matches(State.Document) ?? [];

    /// <summary>The lines that show.</summary>
    public IReadOnlyList<LineExcerpt> Excerpts => State is null ? found.Excerpts
        : State.Excerpts is { Count: > 0 } excerpts ? excerpts
        : [new LineExcerpt(0, State.Document.Buffer.LineCount - 1)];

    /// <summary>Takes over what a newer search found; a text without a match keeps showing the same lines.</summary>
    public void Show(FileMatches matches)
    {
        found = matches;
        Error = null;
        if (State is not null)
        {
            search.Shown?.CopyTo(State.Find);
            ShowMatches(State, keep: false);
        }
    }

    /// <summary>Opens the text, or moves on to the editor another tab opened or closed.</summary>
    /// <returns>The editor, or null when the file cannot be read.</returns>
    public TextEditorState? Load()
    {
        var shared = search.Registry.FindShared(Path, ownsSource ? source : null);
        if (shared is not null && !ReferenceEquals(shared, source))
        {
            Attach(shared, owned: false);
        }
        else if (shared is null && source is null or { IsDisposed: true } && Error is null)
        {
            Open();
        }

        return State;
    }

    /// <summary>Follows what happened to the text since the last frame.</summary>
    public void Update(TextEditorPreferences preferences)
    {
        if (source is { IsDisposed: true })
        {
            Load();
        }

        if (State is not { } state || source is not { } document)
        {
            return;
        }

        document.ApplyPreferences(preferences);
        document.BeginFrame();
        document.CheckSource();
        if (state.Settings != document.State.Settings)
        {
            state.Settings = document.State.Settings;
        }

        if (refresh)
        {
            ShowMatches(state, keep: !reloaded);
            (refresh, reloaded) = (false, false);
        }
    }

    /// <summary>Shows more lines above or below an excerpt.</summary>
    public void Extend(LineExcerpt excerpt, int above, int below)
    {
        if (State is { } state)
        {
            state.Excerpts = [.. state.Excerpts, new LineExcerpt(Math.Max(0, excerpt.First - above),
                Math.Min(state.Document.Buffer.LineCount - 1, excerpt.Last + below))];
        }
    }

    /// <summary>The 1-based line to open the file at: the caret's once the user was in the text, else the first
    /// match's.</summary>
    public int CurrentLine() => State is not { } state ? found.Excerpts[0].First + 1
        : state.Document.Buffer.LineOf(state.Document.Primary.Caret is > 0 and var caret ? caret
            : Matches is [var first, ..] ? first.Start : 0) + 1;

    /// <summary>Selects a match and makes sure its line shows.</summary>
    /// <returns>The match's line.</returns>
    public int Select(FindMatch match)
    {
        var state = State!;
        var line = state.Document.Buffer.LineOf(match.Start);
        IsCollapsed = false;
        if (!Excerpts.Any(excerpt => line >= excerpt.First && line <= excerpt.Last))
        {
            state.Excerpts = [.. state.Excerpts, .. SearchExcerpts.Around(state.Document.Buffer, [match])];
        }

        state.RevealOffset(match.End);
        state.Document.SetSelections([new TextSelection(match.Start, match.End)]);
        return line;
    }

    /// <summary>Replaces every match as one step.</summary>
    public void ReplaceAll(string replacement)
    {
        var state = State!;
        state.Find.Replacement = replacement;
        var edits = state.Find.ReplaceAllEdits(state.Document);
        var before = state.Document.Buffer;
        var shown = Excerpts.Select(excerpt => (From: before.LineStart(excerpt.First),
            To: before.LineStart(excerpt.Last) + before.LineLength(excerpt.Last))).ToList();
        Edit(edits, "Replace all");

        // The replacement may hold line breaks, so the shown lines move with the text rather than by a line count.
        var after = state.Document.Buffer;
        state.Excerpts = [.. shown.Select(range => new LineExcerpt(after.LineOf(TextEdit.Map(range.From, edits)),
            after.LineOf(TextEdit.Map(range.To, edits))))];
    }

    /// <summary>Edits the text as one step, which undoing in the search tab also reverts.</summary>
    public void Edit(IReadOnlyList<TextEdit> edits, string label)
    {
        var before = ownsSource ? null : State!.Text;
        State!.ApplyEdits(edits, label);
        if (before is not null)
        {
            search.RecordShared(Path, label, before, State.Text);
        }
    }

    /// <summary>Writes the edits to the file.</summary>
    /// <returns>Why the file was not written, or null.</returns>
    public string? Save(bool overwrite)
    {
        Error = IsDirty ? source!.Save(overwrite && source.Conflict is not null).Error : null;
        return Error;
    }

    /// <summary>Drops the edits and reads the file again.</summary>
    public void Reload()
    {
        Error = null;
        source?.Reload();
    }

    /// <inheritdoc />
    public void Dispose() => LetGo();

    void Open()
    {
        try
        {
            var context = new DocumentOpenContext(Path, $"{search.Id}#{Path}", new FileInfo(Path).IsReadOnly,
                search.History);
            Attach(new TextWorkspaceDocument(context, search.Preferences, search.Registry, search.Logger), owned: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LetGo();
            Error = exception.Message;
        }
    }

    void Attach(TextWorkspaceDocument document, bool owned)
    {
        var (previous, excerpts) = (State?.Text, State?.Excerpts);
        var unsaved = KeepsEdits ? previous : null;
        LetGo();
        (source, ownsSource) = (document, owned);
        if (unsaved is not null && !document.IsDirty)
        {
            document.State.ApplyEdits([new TextEdit(0, document.State.Document.Buffer.Length, unsaved)], "Edit text");
        }

        var state = document.CreateView(search.LanguageOf(Path));
        UnbindSearchKeys(state.Keymap);
        state.Find.ShowMatches = true;
        search.Shown?.CopyTo(state.Find);
        State = state;
        if (excerpts is not null && previous == state.Text)
        {
            state.Excerpts = excerpts;
        }
        else
        {
            ShowMatches(state, keep: false);
        }

        state.Document.Changed += OnTextChanged;
        document.Changed += search.RaiseChanged;
        search.RaiseChanged();
    }

    // The search has its own bar and keys, and selecting all would reach the lines that do not show.
    static void UnbindSearchKeys(EditorKeymap keymap)
    {
        foreach (var (key, modifiers) in new[]
                 {
                     (KeyboardKey.F3, Guinevere.KeyModifiers.None), (KeyboardKey.F3, Guinevere.KeyModifiers.Shift),
                     (KeyboardKey.F, Guinevere.KeyModifiers.Control), (KeyboardKey.H, Guinevere.KeyModifiers.Control),
                     (KeyboardKey.A, Guinevere.KeyModifiers.Control), (KeyboardKey.G, Guinevere.KeyModifiers.Control),
                 })
        {
            keymap.Unbind(new KeyChord(key, modifiers));
        }
    }

    void ShowMatches(TextEditorState state, bool keep)
    {
        var around = SearchExcerpts.Around(state.Document.Buffer, Matches);
        state.Excerpts = around.Count == 0 ? state.Excerpts.Count > 0 ? state.Excerpts : found.Excerpts
            : keep ? [.. state.Excerpts, .. around] : around;
    }

    // Undo and reading the file again report no edits to move the shown lines by; only the latter has nothing to redo.
    void OnTextChanged(DocumentChange change)
    {
        if (change.Edits.Count == 0 && State is { } state)
        {
            refresh = true;
            reloaded |= !state.Document.CanUndo && !state.Document.CanRedo;
        }
    }

    void LetGo()
    {
        if (source is null || State is null)
        {
            return;
        }

        State.Document.Changed -= OnTextChanged;
        State.Detach();
        source.Changed -= search.RaiseChanged;
        if (ownsSource)
        {
            source.Dispose();
        }

        (source, State, ownsSource) = (null, null, false);
    }
}
