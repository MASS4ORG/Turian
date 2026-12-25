namespace Gaya.Host;

/// <summary>
/// The documents <see cref="WorkspaceDocuments"/> holds as a tab strip directly under the menu bar. A tab marks unsaved
/// edits with a dot, a comparison with a plus and minus, a read-only source with a lock and a conflict with a warning.
/// </summary>
/// <param name="documents">The documents shown.</param>
/// <param name="host">The document service whose active document the strip switches.</param>
/// <param name="requests">Closes a document, asking first when it has unsaved edits.</param>
public sealed class WorkspaceTabsChrome(WorkspaceDocuments documents, IDocumentService host,
    Action<WorkspaceDocumentTab> requests) : IChromeItem
{
    /// <summary>Strip height, also reported to the workbench through the descriptor.</summary>
    public const float Height = 26f;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var tabs = documents.Tabs;
        if (tabs.Count == 0)
        {
            return;
        }

        var active = documents.Active?.Id;
        var strip = gui.TabStrip(ref active, BuildTabs, id: "documents");
        strip.Height(Height);
        if (strip.Changed && active is not null)
        {
            host.Activate(active);
        }

        void BuildTabs(TabBuilder builder)
        {
            foreach (var tab in tabs)
            {
                builder.Tab(TitleOf(gui, tab), closable: true, key: tab.Id, modified: tab.Document.IsDirty,
                    onClose: () => requests(tab));
            }
        }
    }

    /// <summary>The theme icons a tab shows ahead of its title: a comparison, its own icon, a conflict, a read-only source.</summary>
    /// <param name="document">The tab's document.</param>
    /// <returns>The icon ids.</returns>
    public static IEnumerable<string> Markers(IWorkspaceDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (DiffDocuments.IsDiff(document.Id))
        {
            yield return Icons.Diff;
        }

        if (document.Icon is { } icon)
        {
            yield return icon;
        }

        if (document.Conflict is not null)
        {
            yield return Icons.LogWarning;
        }

        if (document.IsReadOnly)
        {
            yield return Icons.Lock;
        }
    }

    static Content TitleOf(Gui gui, WorkspaceDocumentTab tab)
    {
        Content[] markers = [.. Markers(tab.Document).Select(id => (Content)gui.ResolveIcon(id))];
        return markers.Length == 0
            ? tab.Title
            : Content.Row([.. markers, tab.Title]).Labeled(tab.Title);
    }
}
