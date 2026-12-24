namespace Gaya.Tests;

/// <summary>The task file service follows saved changes, new task folders and workspace switches, and goes quiet once disposed.</summary>
public sealed class WorkspaceTaskFilesTests : IDisposable
{
    static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(30);

    readonly TaskWorkspaceFolder first = new();
    readonly TaskWorkspaceFolder second = new();
    readonly WorkspaceContext workspace = new();
    int changes;

    /// <inheritdoc/>
    public void Dispose()
    {
        first.Dispose();
        second.Dispose();
    }

    static string One(string label) => "{ \"tasks\": [ { \"label\": \"" + label + "\", \"command\": \"x\" } ] }";

    WorkspaceTaskFiles Follow(TaskWorkspaceFolder folder)
    {
        workspace.Set(folder.Root, new Dictionary<string, string>());
        var files = new WorkspaceTaskFiles(workspace, NullLogger.Instance, Settle);
        files.Changed += () => Interlocked.Increment(ref changes);
        return files;
    }

    static async Task Until(Func<bool> condition) => await TaskTestProcesses.Until(condition);

    /// <summary>A saved change to the file is read again and announced.</summary>
    [Fact]
    public async Task ASavedChangeIsReadAgain()
    {
        first.Write(".gaya/tasks.json", One("old"));
        using var files = Follow(first);
        Assert.Equal("old", Assert.Single(files.Reload().Tasks).Label);

        first.Write(".gaya/tasks.json", One("new"));

        await Until(() => files.Current.Tasks is [{ Label: "new" }]);
        Assert.True(Volatile.Read(ref changes) > 0);
    }

    /// <summary>A task folder created after the workspace opened is noticed, and its file is read.</summary>
    [Fact]
    public async Task ATaskFolderCreatedLaterIsNoticed()
    {
        using var files = Follow(first);
        Assert.Same(WorkspaceTaskFileResult.None, files.Reload());

        first.Write(".vscode/tasks.json", """{ "version": "2.0.0", "tasks": [ { "label": "late", "type": "shell", "command": "x" } ] }""");

        await Until(() => files.Current.Tasks is [{ Label: "late" }]);
        Assert.Equal(WorkspaceTaskFileFormat.VsCode, files.Current.Format);

        first.Write(".gaya/tasks.json", One("native"));
        await Until(() => files.Current.Tasks is [{ Label: "native" }]);
    }

    /// <summary>Deleting the file hands over to the next format only because the earlier one is now missing.</summary>
    [Fact]
    public async Task DeletingTheNativeFileFallsBackToTheNextFormat()
    {
        first.Write(".vscode/tasks.json", """{ "version": "2.0.0", "tasks": [ { "label": "code", "type": "shell", "command": "x" } ] }""");
        var native = first.Write(".gaya/tasks.json", One("native"));
        using var files = Follow(first);
        Assert.Equal(WorkspaceTaskFileFormat.Gaya, files.Reload().Format);

        File.Delete(native);

        await Until(() => files.Current.Format == WorkspaceTaskFileFormat.VsCode);
        Assert.Equal("code", Assert.Single(files.Current.Tasks).Label);
    }

    /// <summary>A switch of workspace drops the old result at once, then reads the new folder.</summary>
    [Fact]
    public async Task SwitchingWorkspaceDropsTheOldResultThenReadsTheNewOne()
    {
        first.Write(".gaya/tasks.json", One("one"));
        second.Write(".gaya/tasks.json", One("two"));
        using var release = new ManualResetEventSlim(true);
        var root = first.Root;
        var switcher = 0;
        var context = Substitute.For<IWorkspaceContext>();
        context.RootPath.Returns(_ =>
        {
            // Holds the reload on the other thread back until the dropped result was seen.
            if (switcher != 0 && Environment.CurrentManagedThreadId != switcher)
            {
                Assert.True(release.Wait(TimeSpan.FromSeconds(60)));
            }

            return root;
        });
        using var files = new WorkspaceTaskFiles(context, NullLogger.Instance, Settle);
        files.Changed += () => Interlocked.Increment(ref changes);
        files.Reload();
        Assert.Equal("one", Assert.Single(files.Current.Tasks).Label);

        release.Reset();
        switcher = Environment.CurrentManagedThreadId;
        root = second.Root;
        context.Changed += Raise.Event<Action>();

        Assert.Same(WorkspaceTaskFileResult.None, files.Current);
        release.Set();
        await Until(() => files.Current.Tasks is [{ Label: "two" }] && Volatile.Read(ref changes) > 0);
    }

    /// <summary>A change in the folder that was left does not reach the service that now follows another one.</summary>
    [Fact]
    public async Task ChangesOfTheFolderThatWasLeftAreIgnored()
    {
        first.Write(".gaya/tasks.json", One("one"));
        second.Write(".gaya/tasks.json", One("two"));
        using var files = Follow(first);
        workspace.Set(second.Root, new Dictionary<string, string>());
        await Until(() => files.Current.Tasks is [{ Label: "two" }]);
        var before = Volatile.Read(ref changes);

        first.Write(".gaya/tasks.json", One("changed"));
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.Equal(before, Volatile.Read(ref changes));
        Assert.Equal("two", Assert.Single(files.Current.Tasks).Label);
    }

    /// <summary>Once disposed the service reads and announces nothing.</summary>
    [Fact]
    public async Task ADisposedServiceStaysQuiet()
    {
        first.Write(".gaya/tasks.json", One("old"));
        var files = Follow(first);
        files.Reload();
        files.Dispose();
        var before = Volatile.Read(ref changes);

        first.Write(".gaya/tasks.json", One("new"));
        workspace.Set(second.Root, new Dictionary<string, string>());
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.Equal(before, Volatile.Read(ref changes));
        Assert.Equal("old", Assert.Single(files.Current.Tasks).Label);
        files.Dispose();
    }

    /// <summary>A read that began in a folder that was left is returned to its caller but never becomes the current result.</summary>
    [Fact]
    public void ALateReadOfTheFolderThatWasLeftIsNotPublished()
    {
        first.Write(".gaya/tasks.json", One("one"));
        second.Write(".gaya/tasks.json", One("two"));
        using var files = Follow(first);
        files.Reload();
        workspace.Set(second.Root, new Dictionary<string, string>());

        var late = files.Reload();

        Assert.Equal("two", Assert.Single(late.Tasks).Label);
        Assert.Equal("two", Assert.Single(files.Current.Tasks).Label);
    }
}
