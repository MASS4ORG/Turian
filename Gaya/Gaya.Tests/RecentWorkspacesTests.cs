namespace Gaya.Tests;

/// <summary>The recent folders are absolute, unique under the platform's path comparison, bounded and crash-proof.</summary>
public sealed class RecentWorkspacesTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-recent-{Guid.NewGuid():N}");
    readonly IEditorSettings store = Substitute.For<IEditorSettings>();

    /// <inheritdoc/>
    public RecentWorkspacesTests() => Directory.CreateDirectory(root);

    /// <inheritdoc/>
    public void Dispose() => TestFiles.Delete(root);

    string Folder(string name)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>A folder added again moves to the front once, without its trailing separator, and is persisted.</summary>
    [Fact]
    public void AddPutsTheFolderFirstOnce()
    {
        var recent = new RecentWorkspaces(store);
        var changes = 0;
        recent.Changed += () => changes++;

        recent.Add(Folder("a"));
        recent.Add(Folder("b"));
        recent.Add(Folder("a") + Path.DirectorySeparatorChar);

        Assert.Equal([Folder("a"), Folder("b")], recent.Paths);
        Assert.Equal(3, changes);
        store.Received(3).NotifyChanged(RecentWorkspacesSettings.PageId);
    }

    /// <summary>The list keeps the newest folders only.</summary>
    [Fact]
    public void AddKeepsTheNewestCapacityFolders()
    {
        var recent = new RecentWorkspaces(store);

        for (var index = 0; index < RecentWorkspacesSettings.Capacity + 3; index++)
        {
            recent.Add(Folder($"f{index}"));
        }

        Assert.Equal(RecentWorkspacesSettings.Capacity, recent.Paths.Count);
        Assert.Equal(Folder($"f{RecentWorkspacesSettings.Capacity + 2}"), recent.Paths[0]);
        Assert.DoesNotContain(Folder("f0"), recent.Paths);
    }

    /// <summary>Remove reports whether the folder was listed and persists only a real change.</summary>
    [Fact]
    public void RemoveForgetsAListedFolderOnly()
    {
        var recent = new RecentWorkspaces(store);
        recent.Add(Folder("a"));
        store.ClearReceivedCalls();

        Assert.False(recent.Remove(Folder("missing")));
        Assert.False(recent.Remove("\0"));
        Assert.True(recent.Remove(Folder("a") + Path.DirectorySeparatorChar));

        Assert.Empty(recent.Paths);
        store.Received(1).NotifyChanged(RecentWorkspacesSettings.PageId);
    }

    /// <summary>Whatever a hand-edited or older settings file holds, restoring it does not throw and keeps what is usable.</summary>
    [Fact]
    public void RestoredPathsDropInvalidEntriesAndNormalizeTheRest()
    {
        var settings = new RecentWorkspacesSettings
        {
            Paths = ["", "  ", "bad\0path", Folder("a") + Path.DirectorySeparatorChar, Folder("a"), Folder("b")],
        };

        Assert.Equal([Folder("a"), Folder("b")], settings.Paths);
        settings.Paths = null!;
        Assert.Empty(settings.Paths);
    }

    /// <summary>Paths differing only in case are one folder where the file system ignores case, two elsewhere.</summary>
    [Fact]
    public void CaseDecidesIdentityLikeTheFileSystemDefault()
    {
        var upper = Path.Combine(root, "Same");
        var lower = Path.Combine(root, "same");
        var settings = new RecentWorkspacesSettings { Paths = [upper, lower] };

        var ignoresCase = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        string[] expected = ignoresCase ? [upper] : [upper, lower];
        Assert.Equal(expected, settings.Paths);
    }

    /// <summary>The tracker records the folder that is open, then each folder the workspace changes to.</summary>
    [Fact]
    public void TrackerRecordsOpenAndChangedFolders()
    {
        var recent = new RecentWorkspaces(store);
        var context = new WorkspaceContext();
        context.Set(Folder("a"), new Dictionary<string, string>());

        using var tracker = new RecentWorkspacesTracker(context, recent);
        context.Set(Folder("b"), new Dictionary<string, string>());
        context.Set(Folder("b"), new Dictionary<string, string> { ["x"] = "1" });

        Assert.Equal([Folder("b"), Folder("a")], recent.Paths);
    }

    /// <summary>A folder that is gone, or no folder at all, is not remembered, and a disposed tracker stops listening.</summary>
    [Fact]
    public void TrackerIgnoresMissingFoldersAndStopsWhenDisposed()
    {
        var recent = new RecentWorkspaces(store);
        var context = new WorkspaceContext();
        var tracker = new RecentWorkspacesTracker(context, recent);

        context.Set(Path.Combine(root, "gone"), new Dictionary<string, string>());
        context.Set(null, new Dictionary<string, string>());
        tracker.Dispose();
        context.Set(Folder("a"), new Dictionary<string, string>());

        Assert.Empty(recent.Paths);
    }

    /// <summary>The switcher names a folder by its last segment, and a drive root by itself.</summary>
    [Fact]
    public void SwitcherTitlesAFolderByItsName()
    {
        Assert.Equal("proj", RecentWorkspacesChrome.TitleOf(Path.Combine(root, "proj") + Path.DirectorySeparatorChar));
        var drive = Path.GetPathRoot(root)!;
        Assert.Equal(drive, RecentWorkspacesChrome.TitleOf(drive));
    }
}
