namespace Gaya.Host;

/// <summary>The kind every existing folder belongs to: it publishes the folder as the workspace and nothing more.</summary>
public sealed class FolderWorkspaceKind(IWorkspaceContext context) : IWorkspaceKind
{
    /// <summary>The identifier of the plain folder kind.</summary>
    public const string KindId = "gaya.folder";

    static readonly IReadOnlyDictionary<string, string> NoProperties = new Dictionary<string, string>();

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public string DisplayName => "Folder";

    /// <inheritdoc />
    public int Detect(string folder) => Directory.Exists(folder) ? 1 : 0;

    /// <inheritdoc />
    public bool CanHandOver(IWorkspaceKind next) => true;

    /// <inheritdoc />
    public void Open(WorkspaceOpenRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        (context as IWorkspaceContextWriter)?.Set(request.Folder, NoProperties);
    }
}
