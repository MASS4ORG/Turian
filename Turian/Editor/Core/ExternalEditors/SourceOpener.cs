namespace Turian.Editor.Core;

/// <summary>
/// Opens a source file at a position: as a workspace document when a contributed kind claims it, in the external
/// editor for a script of the open project, and with the program the operating system associates with it otherwise.
/// For code and text files the user's editor preference decides first: the built-in editor or the chosen IDE.
/// </summary>
[InternalService(InternalServiceLifetime.Singleton, typeof(ISourceOpener))]
public sealed class SourceOpener(
    AssetWorkspace workspace,
    CodeOpener code,
    ExternalEditorLauncher launcher,
    AssetTypeCatalog? types = null) : ISourceOpener
{
    readonly AssetTypeCatalog catalog = types ?? new AssetTypeCatalog();

    /// <inheritdoc />
    public bool CanOpenInStudio(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return workspace.KindFor(Path.GetFullPath(path)) is not null;
    }

    /// <inheritdoc />
    /// <remarks>A document opens before the first await, so a caller on the UI thread opens it there.</remarks>
    public Task<bool> OpenAsync(string path, int line = 0, int column = 0, CancellationToken cancellation = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellation.ThrowIfCancellationRequested();

        var full = Path.GetFullPath(path);
        var claimed = workspace.KindFor(full) is not null;
        switch (code.RouteFor(catalog, full, claimed))
        {
            case CodeFileRoute.Studio:
                return Task.FromResult(OpenInStudio(full, line, column));

            case CodeFileRoute.Ide:
                return code.OpenAsync(full, line > 0 ? line : null, column > 0 ? column : null);

            case CodeFileRoute.SystemBuiltInMissing:
                code.ReportBuiltInEditorMissing();
                return launcher.OpenWithSystemAsync(full);
        }

        if (claimed)
        {
            return Task.FromResult(OpenInStudio(full, line, column));
        }

        if (string.Equals(Path.GetExtension(full), ".cs", StringComparison.OrdinalIgnoreCase)
            && code.ContextFor() is not null)
        {
            return code.OpenAsync(full, line > 0 ? line : null, column > 0 ? column : null);
        }

        return launcher.OpenWithSystemAsync(full);
    }

    // A kind that claims the file keeps it, so a document that fails to open does not fall through to another program.
    bool OpenInStudio(string path, int line, int column)
    {
        if (workspace.Open(path) is not { } opened)
        {
            return false;
        }

        if (line > 0 && opened.Document is INavigableDocument navigable)
        {
            navigable.Reveal(line, Math.Max(1, column));
        }

        return true;
    }
}
