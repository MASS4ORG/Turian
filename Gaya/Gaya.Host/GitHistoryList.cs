using System.Globalization;

namespace Gaya.Host;

/// <summary>
/// The History tab of the Source Control panel: the commits of the current branch or of one file, newest first, a page
/// at a time. A commit unfolds into the files it changed, and a file opens as a diff document; the list reloads itself
/// when the branch or HEAD changes.
/// </summary>
/// <param name="model">The Git state whose history is listed.</param>
/// <param name="tabs">Shows a file's diff as a document.</param>
/// <param name="localization">Translates the text; null leaves it in English.</param>
sealed class GitHistoryList(GitModel model, GitDiffTabs tabs, IShellLocalization? localization)
{
    const string Id = SourceControlPanel.PanelId + "/history";

    readonly List<TreeItem> rows = [];
    readonly TreeViewState tree = new();
    readonly HashSet<string> requested = new(StringComparer.Ordinal);
    IReadOnlyList<TreeItem> commits = [];
    IReadOnlyList<TreeViewColumn> columns = [];
    float columnsScale;
    string? requestedFor;
    string? openError;
    int builtVersion = -1;

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => localization?.T(source) ?? source;

    /// <summary>Draws the list into the current node.</summary>
    /// <param name="gui">The GUI for this frame.</param>
    /// <param name="snapshot">The Git data of this frame.</param>
    public void Render(Gui gui, GitPanelSnapshot snapshot)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(snapshot.State, snapshot);
        }

        var view = snapshot.History;
        if (view.Path is { } path)
        {
            using (gui.Node(-1, -1, Id + "/file").ExpandWidth().Direction(Axis.Horizontal).Wrap(0)
                       .Gap(Theme.Scale(Theme.Gap)).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(string.Format(CultureInfo.CurrentCulture, T(L("History of {0}")), path), Theme.Text(12f),
                    Theme.InkDim, centerInRect: false);
                if (gui.Button(T(L("Show All Commits")), id: Id + "/all"))
                {
                    _ = model.ShowHistoryOfAsync(null);
                }
            }
        }

        if ((openError ?? view.Error) is { } error)
        {
            gui.DrawText(error, Theme.Text(12f), Theme.Error, centerInRect: false);
        }

        using (gui.Node(-1, -1, Id + "/list").Expand().Enter())
        {
            gui.TreeView(tree, rows, OnClick, columns: columns, id: Id + "/tree");
        }

        if (view.HasMore && gui.Button(T(L("Load More")), enabled: !view.IsLoading, id: Id + "/more"))
        {
            _ = model.LoadHistoryAsync(more: true);
        }

        if (view.IsLoading || model.History.IsLoading)
        {
            gui.RequestFrame();
        }
    }

    void Prepare(GitState state, GitPanelSnapshot snapshot)
    {
        if (columns.Count == 0 || MathF.Abs(columnsScale - Theme.Scale(1f)) > 0.001f)
        {
            columnsScale = Theme.Scale(1f);
            columns = [GitPanelParts.LinesColumn(static item => (item.Tag as FileRow)?.File.Lines)];
        }

        if (requestedFor != state.Root)
        {
            requestedFor = state.Root;
            requested.Clear();
            if (snapshot.History is { Commits.Count: 0, IsLoading: false })
            {
                _ = model.LoadHistoryAsync();
            }
        }

        if (builtVersion != snapshot.Version)
        {
            builtVersion = snapshot.Version;
            commits = [.. snapshot.History.Commits.Select(CommitRow)];
        }

        rows.Clear();
        foreach (var row in commits)
        {
            rows.Add(row);
            if (!tree.IsCollapsed(row.Id, 0))
            {
                AddFiles((GitCommit)row.Tag!, snapshot.History);
            }
        }
    }

    static TreeItem CommitRow(GitCommit commit)
    {
        var refs = commit.Refs.Length > 0 ? $"  [{commit.Refs}]" : string.Empty;
        var when = commit.Date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        return new TreeItem($"{Id}/{commit.Hash}",
            $"{commit.ShortHash}  {commit.Subject}{refs}  —  {commit.Author}, {when}", 0, true, Tag: commit);
    }

    void AddFiles(GitCommit commit, GitHistoryView view)
    {
        if (view.Files.TryGetValue(commit.Hash, out var files))
        {
            rows.AddRange(files.Select(file => new TreeItem($"{Id}/{commit.Hash}/{file.Path}",
                file.OriginalPath is null ? file.Path : $"{file.OriginalPath} → {file.Path}", 1, false,
                gui => gui.Icon(gui.ResolveIcon(GitPanelParts.IconOf(file.Kind))), new FileRow(commit, file))));
            return;
        }

        rows.Add(new TreeItem($"{Id}/{commit.Hash}/loading", T(L("Loading…")), 1, false));
        if (requested.Add(commit.Hash))
        {
            _ = model.LoadCommitFilesAsync(commit.Hash);
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button == MouseButton.Left && click.Item.Tag is FileRow(var commit, var file))
        {
            openError = tabs.Open(new GitDiffTarget(GitDiffSource.Commit, file.Path, file.OriginalPath, commit.Hash),
                SourceControlPanel.PanelId, keep: click.ClickCount >= 2) is { } error ? T(error) : null;
        }
    }

    sealed record FileRow(GitCommit Commit, GitCommitFile File);
}
