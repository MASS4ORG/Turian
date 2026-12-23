using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>
/// The workspace kind that opens the files with a configured extension as text documents and shows comparisons.
/// </summary>
public sealed class TextDocumentKind : IWorkspaceDocumentKind, IDiffDocumentKind
{
    /// <summary>The id of the kind, which the dock layout and the document panels share.</summary>
    public const string KindId = "gaya.text";

    /// <summary>What the kind is called in menus.</summary>
    public const string KindTitle = "Text";

    readonly TextEditorPreferences preferences;
    readonly OpenTextDocuments documents;
    readonly Lazy<ITextDocumentExtension[]> extensions;
    readonly Lazy<ICommittedFiles?> committed;
    readonly Lazy<IStagedFiles?> staged;
    readonly ILogger logger;
    volatile ExtensionCache cache = new(null, []);

    /// <summary>The configured extensions as last parsed, so asking about a path does not parse them again.</summary>
    sealed record ExtensionCache(string? Source, HashSet<string> Extensions);

    /// <summary>Creates the kind.</summary>
    /// <param name="preferences">The settings that name the extensions to open.</param>
    /// <param name="documents">Where opened documents are made known to their panels.</param>
    /// <param name="extensions">The services that add language features to each opened document.</param>
    /// <param name="logger">Where an extension's failure is reported, or null for none.</param>
    public TextDocumentKind(TextEditorPreferences preferences, OpenTextDocuments documents,
        IEnumerable<ITextDocumentExtension> extensions, ILogger<TextDocumentKind>? logger = null)
        : this(preferences, documents, () => extensions, logger: logger)
    {
        ArgumentNullException.ThrowIfNull(extensions);
    }

    // Extensions can depend on the workspace's source opener, so resolve them after kind discovery completes.
    internal TextDocumentKind(TextEditorPreferences preferences, OpenTextDocuments documents,
        Func<IEnumerable<ITextDocumentExtension>> extensions, Func<ICommittedFiles?>? committed = null,
        Func<IStagedFiles?>? staged = null, ILogger<TextDocumentKind>? logger = null)
    {
        this.preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        this.documents = documents ?? throw new ArgumentNullException(nameof(documents));
        ArgumentNullException.ThrowIfNull(extensions);
        this.extensions = new Lazy<ITextDocumentExtension[]>(() => [.. extensions()]);
        this.committed = new Lazy<ICommittedFiles?>(committed ?? (static () => null));
        this.staged = new Lazy<IStagedFiles?>(staged ?? (static () => null));
        this.logger = logger ?? NullLogger<TextDocumentKind>.Instance;
    }

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public string Title => KindTitle;

    /// <inheritdoc />
    public bool CanOpen(string sourcePath)
    {
        var source = preferences.Extensions;
        var current = cache;
        if (!string.Equals(current.Source, source, StringComparison.Ordinal))
        {
            current = new ExtensionCache(source, TextLanguages.ParseExtensions(source));
            cache = current;
        }

        return current.Extensions.Contains(Path.GetExtension(sourcePath));
    }

    /// <inheritdoc />
    public IWorkspaceDocument Open(DocumentOpenContext context)
    {
        var document = new TextWorkspaceDocument(context, preferences, documents, logger);
        foreach (var extension in extensions.Value)
        {
            Attach(extension, document);
        }

        if (committed.Value is { } files)
        {
            document.MarkChanges(files, staged.Value);
        }

        documents.Share(document.SourcePath);

        return document;
    }

    /// <inheritdoc />
    public IWorkspaceDocument OpenDiff(IFileComparison comparison, DocumentOpenContext context) =>
        new DiffDocument(comparison, context, preferences, documents, staged.Value, logger);

    // An extension that fails to start serves nothing, and the document opens all the same.
    void Attach(ITextDocumentExtension extension, TextWorkspaceDocument document)
    {
        try
        {
            if (extension.Attach(document) is { } attachment)
            {
                document.Own(attachment);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "{Extension} could not serve {Path}", extension.GetType().Name,
                document.SourcePath);
        }
    }
}
