using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>
/// One text file open as a workspace tab. It owns the editor state of the file, keeps its encoding and line breaks
/// when it writes the file back, notices changes made to the file elsewhere and shares its undo steps with the
/// workspace history.
/// </summary>
public sealed partial class TextWorkspaceDocument : IWorkspaceDocument, INavigableDocument, ITextDocumentHost
{
    static readonly ConditionalWeakTable<TextEditorState, TextWorkspaceDocument> Owners = new();

    readonly bool openedReadOnly;
    readonly TextEditorPreferences preferences;
    readonly IDocumentHistory history;
    readonly OpenTextDocuments? registry;
    readonly ILogger logger;
    readonly List<IDisposable> resources = [];
    string? notice;
    (bool Dirty, bool ReadOnly, string? Conflict) published;

    /// <summary>Opens a text file.</summary>
    /// <param name="context">The file, its workspace id, read-only flag and undo history.</param>
    /// <param name="preferences">The settings the editor starts with.</param>
    /// <param name="registry">Where the document makes itself known to its panel, or null for none.</param>
    /// <param name="logger">Where problems of its extensions are reported, or null for none.</param>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public TextWorkspaceDocument(DocumentOpenContext context, TextEditorPreferences preferences,
        OpenTextDocuments? registry = null, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(preferences);
        Id = context.DocumentId;
        SourcePath = context.SourcePath;
        LanguageId = FileLanguages.IdOf(SourcePath) ?? FileLanguages.PlainText;
        openedReadOnly = context.IsReadOnly;
        history = context.History;
        this.registry = registry;
        this.logger = logger ?? NullLogger.Instance;
        State = new TextEditorState(string.Empty, LocalLanguageServices.ForLanguage(LanguageId))
        {
            Keymap = CreateKeymap(),
        };
        Owners.Add(State, this);
        this.preferences = preferences;
        var (bytes, stamp) = ReadSource();
        ApplyContent(bytes, stamp);
        State.Document.Changed += OnTextChanged;
        published = (IsDirty, IsReadOnly, Conflict);
        registry?.Add(this);
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public string Kind => TextDocumentKind.KindId;

    /// <inheritdoc />
    public string Title => Path.GetFileName(SourcePath);

    /// <inheritdoc />
    public string SourcePath { get; }

    /// <inheritdoc />
    public string LanguageId { get; }

    /// <inheritdoc />
    public TextEditorState State { get; }

    /// <summary>
    /// Whether the file lacks what the editor holds: its text, line break or encoding was changed, or it is gone and only saving puts it back.
    /// </summary>
    public bool IsDirty => Differs() || (Conflict is not null && !IsReadOnly);

    /// <inheritdoc />
    public bool IsReadOnly => openedReadOnly || encodingReadOnlyReason is not null;

    /// <summary>Why the document may not be edited, or null when it may.</summary>
    public string? ReadOnlyReason =>
        encodingReadOnlyReason ?? (openedReadOnly ? "This document is read-only." : null);

    /// <summary>A message about something that happened to the document, such as a reload; or null.</summary>
    public string? Notice => notice;

    /// <summary>Whether the tab was closed.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>Whether the user asked to go to a line since the box was last shown.</summary>
    internal bool GoToLineRequested { get; set; }

    /// <summary>Where the caret stands while the list of fixes waits for a problem to be reported there, or null.</summary>
    int? fixesAt;

    /// <summary>Lists the fixes of the problem at the caret, once the language service reports one there.</summary>
    internal void ShowFixes() => fixesAt = State.Document.Primary.Caret;

    /// <summary>Opens the list of fixes that waits; a caret that moved away drops it.</summary>
    /// <returns>Whether the list was asked for, which needs the editor's focus.</returns>
    internal bool OpenWaitingFixes()
    {
        if (fixesAt is not { } caret)
        {
            return false;
        }

        if (State.Document.Primary.Caret != caret)
        {
            fixesAt = null;
            return false;
        }

        if (!State.Diagnostics.Any(item => caret >= item.Start && caret <= item.Start + item.Length))
        {
            return false;
        }

        fixesAt = null;
        State.OpenCodeActionMenu();
        return true;
    }

    /// <summary>The shortest time between two looks at the file for changes made elsewhere.</summary>
    public TimeSpan ExternalCheckInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public event Action? Saved;

    /// <inheritdoc />
    public void Reveal(int line, int column) => State.GoTo(Math.Max(line, 1) - 1, Math.Max(column, 1) - 1);

    /// <summary>Where the document's symbols come from, or null when nothing provides them.</summary>
    public IOutlineProvider? Outline { get; private set; }

    /// <inheritdoc />
    public void ShowNotice(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        notice = message;
    }

    /// <inheritdoc />
    public void SetOutline(IOutlineProvider? provider) => Outline = provider;

    /// <summary>Whether the gutter has a breakpoint column.</summary>
    public bool HasBreakpointGutter { get; private set; }

    /// <inheritdoc />
    public void ShowBreakpointGutter(bool show) => HasBreakpointGutter = show;

    /// <summary>Hides the notice.</summary>
    public void DismissNotice() => notice = null;

    /// <summary>Marks the lines that differ from the last commit.</summary>
    /// <param name="files">Reads the committed text.</param>
    /// <param name="staging">Stages single changes, or null when nothing can.</param>
    internal void MarkChanges(ICommittedFiles files, IStagedFiles? staging)
    {
        Marks = new ChangeMarks(files, staging, this, logger);
        Own(Marks);
    }

    /// <summary>Creates a second editor over the text, which shares its undo steps, for a comparison.</summary>
    /// <param name="language">The language features of the second editor.</param>
    internal TextEditorState CreateView(LanguageServices language)
    {
        var view = new TextEditorState(State.Document, language) { Keymap = CreateKeymap(), Settings = State.Settings };
        Owners.Add(view, this);
        return view;
    }

    /// <summary>Captures the text as it would be saved; the result can run on any thread.</summary>
    internal Func<TextFileContent> CaptureContent()
    {
        var (buffer, lineBreak, codec, mark) = (State.Document.Buffer, State.Document.LineBreak, encoding, hasBom);
        return () => new TextFileContent(lineBreak == "\n" ? buffer.Text : buffer.Text.Replace("\n", lineBreak,
            StringComparison.Ordinal), codec, mark, null);
    }

    /// <summary>The marks of the lines that differ from the last commit, or null when nothing provides it.</summary>
    internal ChangeMarks? Marks { get; private set; }

    /// <summary>Hands over something that is released when the document closes, such as a service.</summary>
    /// <param name="resource">The resource.</param>
    internal void Own(IDisposable resource)
    {
        if (IsDisposed)
        {
            resource.Dispose();
            return;
        }

        resources.Add(resource);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        State.Document.Changed -= OnTextChanged;
        Owners.Remove(State);
        registry?.Remove(this);
        foreach (var resource in resources)
        {
            try
            {
                resource.Dispose();
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "A resource of {Path} failed to close", SourcePath);
            }
        }

        resources.Clear();
    }

    // Raises Changed only when something a tab or banner shows differs from what was last announced.
    void Publish()
    {
        var current = (IsDirty, IsReadOnly, Conflict);
        if (current == published)
        {
            return;
        }

        published = current;
        Changed?.Invoke();
    }

    void ApplyReadOnly()
    {
        if (State.Settings.ReadOnly != IsReadOnly)
        {
            State.Settings = State.Settings with { ReadOnly = IsReadOnly };
        }
    }
}
