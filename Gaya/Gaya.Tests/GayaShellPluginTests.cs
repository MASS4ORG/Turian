namespace Gaya.Tests;

/// <summary>
/// The shell plugin gives an application without a document model its tabs, Save, Undo and Exit, without ever letting
/// an exit or a close drop edits the user did not decide about.
/// </summary>
public sealed class GayaShellPluginTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-shell-{Guid.NewGuid():N}");
    readonly ShellHost shell = new();
    readonly FakeKind kind = new();
    readonly GayaApplication application;
    int exits;

    /// <inheritdoc/>
    public GayaShellPluginTests()
    {
        Directory.CreateDirectory(root);
        shell.ExitRequested += () => exits++;
        application = PluginHost.Load([typeof(GayaShellPlugin).Assembly], NullLogger.Instance, services =>
        {
            services.AddSingleton<IShellHost>(shell);
            services.AddSingleton<IWorkspaceDocumentKind>(kind);
        });
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        application.Dispose();
        TestFiles.Delete(root);
    }

    WorkspaceDocuments Documents => application.Services.GetRequiredService<WorkspaceDocuments>();

    UnsavedDocumentsDialog Dialog => application.Services.GetRequiredService<UnsavedDocumentsDialog>();

    void Run(string commandId) => application.Commands.Find(commandId)!.Execute(application.Services);

    bool CanRun(string commandId) => application.Commands.Find(commandId)!.CanExecute?.Invoke(application.Services) ?? true;

    async Task<FakeDocument> OpenDirty(string name)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, "text");
        Assert.True(await Documents.OpenAsync(path, cancellation: TestContext.Current.CancellationToken));
        var document = (FakeDocument)Documents.Active!.Document;
        document.Edit();
        return document;
    }

    /// <summary>The commands, menu entries, shortcuts and chrome the plugin contributes exist and do not collide.</summary>
    [Fact]
    public void ContributionsAreRegistered()
    {
        string[] commands =
        [
            GayaShellPlugin.SaveCommand, GayaShellPlugin.SaveAllCommand, GayaShellPlugin.CloseDocumentCommand,
            GayaShellPlugin.ExitCommand, GayaShellPlugin.UndoCommand, GayaShellPlugin.RedoCommand,
        ];

        Assert.All(commands, id => Assert.NotNull(application.Commands.Find(id)));
        Assert.Contains(GayaShellPlugin.SaveCommand, application.Menus.ItemsFor(MenuIds.File).Select(static item => item.CommandId));
        Assert.Contains(GayaShellPlugin.UndoCommand, application.Menus.ItemsFor(MenuIds.Edit).Select(static item => item.CommandId));
        Assert.Contains("S", application.Shortcuts.DisplayFor(GayaShellPlugin.SaveCommand), StringComparison.Ordinal);
        Assert.Empty(application.Shortcuts.Conflicts);
        Assert.Contains(application.Chrome.All, static item => item.Id == "gaya.shell.documentTabs" && item.Slot == ChromeSlot.TopBar);
        Assert.Contains(application.Chrome.All, static item => item.Id == "gaya.shell.recentWorkspaces" && item.Slot == ChromeSlot.MenuBarStart);
        Assert.Contains(application.Chrome.All, static item => item.Id == "gaya.shell.unsavedDialog" && item.Slot == ChromeSlot.Overlay);
    }

    /// <summary>One service answers as source opener and as the unsaved-files list, and the recent list exists.</summary>
    [Fact]
    public void OneOwnerServesTheContracts()
    {
        var services = application.Services;

        Assert.Same(Documents, services.GetRequiredService<ISourceOpener>());
        Assert.Same(Documents, services.GetRequiredService<IUnsavedDocuments>());
        Assert.NotNull(services.GetRequiredService<IRecentWorkspaces>());
    }

    /// <summary>An application that registers its own source opener keeps it; the plugin only fills the gap.</summary>
    [Fact]
    public void AnApplicationsOwnServicesWin()
    {
        var own = Substitute.For<ISourceOpener>();
        using var custom = PluginHost.Load([typeof(GayaShellPlugin).Assembly], NullLogger.Instance, services =>
        {
            services.AddSingleton<IShellHost>(shell);
            services.AddSingleton(own);
        });

        Assert.Same(own, custom.Services.GetRequiredService<ISourceOpener>());
    }

    /// <summary>With nothing unsaved, Exit leaves at once and asks nothing.</summary>
    [Fact]
    public void ExitWithoutUnsavedWorkExitsAtOnce()
    {
        Run(GayaShellPlugin.ExitCommand);

        Assert.Equal(1, exits);
        Assert.False(Dialog.IsOpen);
    }

    /// <summary>Cancelling the question keeps the application running with its edits.</summary>
    [Fact]
    public async Task CancellingExitKeepsRunning()
    {
        var document = await OpenDirty("a.txt");

        Run(GayaShellPlugin.ExitCommand);
        Assert.True(Dialog.IsOpen);
        Assert.Equal(0, exits);

        Dialog.Dismiss();

        Assert.Equal(0, exits);
        Assert.False(Dialog.IsOpen);
        Assert.True(document.IsDirty);
    }

    /// <summary>Asking again while the question is open neither stacks questions nor exits.</summary>
    [Fact]
    public async Task ASecondExitRequestWhileAskingIsIgnored()
    {
        await OpenDirty("a.txt");

        Run(GayaShellPlugin.ExitCommand);
        Run(GayaShellPlugin.ExitCommand);
        Dialog.Decide(UnsavedChoice.Discard);

        Assert.Equal(1, exits);
    }

    /// <summary>Don't Save exits and leaves the file as it is on disk.</summary>
    [Fact]
    public async Task DiscardingExitsWithoutSaving()
    {
        var document = await OpenDirty("a.txt");

        Run(GayaShellPlugin.ExitCommand);
        Dialog.Decide(UnsavedChoice.Discard);

        Assert.Equal(1, exits);
        Assert.Equal(0, document.Saves);
    }

    /// <summary>Save exits only after every document was written; a failure keeps the application and the edits.</summary>
    [Fact]
    public async Task SavingBeforeExitNeedsEverySaveToSucceed()
    {
        var failing = await OpenDirty("a.txt");
        var passing = await OpenDirty("b.txt");
        failing.OnSave = static () => DocumentSaveResult.Failed("disk full");

        Run(GayaShellPlugin.ExitCommand);
        Dialog.Decide(UnsavedChoice.Save);

        Assert.Equal(0, exits);
        Assert.True(failing.IsDirty);
        Assert.False(passing.IsDirty);

        failing.OnSave = static () => DocumentSaveResult.Saved;
        Run(GayaShellPlugin.ExitCommand);
        Dialog.Decide(UnsavedChoice.Save);

        Assert.Equal(1, exits);
        Assert.False(failing.IsDirty);
    }

    /// <summary>A clean document closes without a question; a dirty one asks, and only Save or Don't Save closes it.</summary>
    [Fact]
    public async Task ClosingAsksOnlyAboutUnsavedEdits()
    {
        var document = await OpenDirty("a.txt");

        Run(GayaShellPlugin.CloseDocumentCommand);
        Assert.True(Dialog.IsOpen);
        Dialog.Dismiss();
        Assert.Equal(0, document.Disposals);

        document.OnSave = static () => DocumentSaveResult.Failed("locked");
        Run(GayaShellPlugin.CloseDocumentCommand);
        Dialog.Decide(UnsavedChoice.Save);
        Assert.Equal(0, document.Disposals);
        Assert.True(document.IsDirty);

        Run(GayaShellPlugin.CloseDocumentCommand);
        Dialog.Decide(UnsavedChoice.Discard);
        Assert.Equal(1, document.Disposals);

        var clean = await OpenDirty("b.txt");
        clean.Reload();
        Run(GayaShellPlugin.CloseDocumentCommand);
        Assert.False(Dialog.IsOpen);
        Assert.Equal(1, clean.Disposals);
    }

    /// <summary>Save and Undo are available exactly when the active document can use them.</summary>
    [Fact]
    public async Task SaveAndUndoFollowTheActiveDocument()
    {
        Assert.False(CanRun(GayaShellPlugin.SaveCommand));
        Assert.False(CanRun(GayaShellPlugin.SaveAllCommand));
        Assert.False(CanRun(GayaShellPlugin.UndoCommand));
        Assert.False(CanRun(GayaShellPlugin.CloseDocumentCommand));

        var document = await OpenDirty("a.txt");
        var value = 1;
        Documents.Active!.History.Record("Edit", () => value = 0, () => value = 1);

        Assert.True(CanRun(GayaShellPlugin.SaveCommand));
        Assert.True(CanRun(GayaShellPlugin.SaveAllCommand));
        Assert.True(CanRun(GayaShellPlugin.UndoCommand));
        Assert.False(CanRun(GayaShellPlugin.RedoCommand));

        Run(GayaShellPlugin.UndoCommand);
        Assert.Equal(0, value);
        Assert.True(CanRun(GayaShellPlugin.RedoCommand));

        Run(GayaShellPlugin.SaveCommand);
        Assert.Equal(1, document.Saves);
        Assert.False(CanRun(GayaShellPlugin.SaveCommand));

        document.Edit();
        document.IsReadOnly = true;
        Assert.False(CanRun(GayaShellPlugin.SaveCommand));
    }

    /// <summary>
    /// Another folder closes the open files, asks about unsaved work first, and each folder gets its own back.
    /// </summary>
    [Fact]
    public async Task EveryFolderKeepsItsOwnTabs()
    {
        var services = application.Services;
        var opener = services.GetRequiredService<IWorkspaceOpener>();
        var tabs = services.GetRequiredService<WorkspaceFileTabs>();
        var first = Directory.CreateDirectory(Path.Combine(root, "first")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "second")).FullName;
        string[] Open() => [.. Documents.Tabs.Select(static tab => tab.Title)];
        opener.Open(first);
        await OpenDirty("first/a.txt");
        await OpenDirty("first/b.txt");
        Assert.True(await Documents.OpenAsync(Path.Combine(first, "a.txt"),
            cancellation: TestContext.Current.CancellationToken));

        opener.Open(second);
        Assert.True(Dialog.IsOpen);
        Dialog.Dismiss();
        Assert.Equal(["a.txt", "b.txt"], Open());
        Assert.Equal(first, services.GetRequiredService<IWorkspaceContext>().RootPath);

        opener.Open(second);
        Dialog.Decide(UnsavedChoice.Save);
        Assert.Empty(Open());
        Assert.Equal(second, services.GetRequiredService<IWorkspaceContext>().RootPath);
        await OpenDirty("second/c.txt");
        Documents.SaveAll();
        tabs.Remember();

        File.Delete(Path.Combine(first, "b.txt"));
        opener.Open(first);
        Assert.Equal(["a.txt"], Open());
        Assert.Equal("a.txt", Documents.Active!.Title);
        opener.Open(second);
        Assert.Equal(["c.txt"], Open());
    }

    /// <summary>Opening the folder that is open already leaves its tabs and unsaved edits alone.</summary>
    [Fact]
    public async Task TheSameFolderKeepsItsTabs()
    {
        var opener = application.Services.GetRequiredService<IWorkspaceOpener>();
        opener.Open(root);
        var document = await OpenDirty("a.txt");

        opener.Open(root);

        Assert.False(Dialog.IsOpen);
        Assert.True(document.IsDirty);
        Assert.Single(Documents.Tabs);
    }

    /// <summary>The unsaved-files service sees edits made through the application's own documents.</summary>
    [Fact]
    public async Task GitCanSeeUnsavedEdits()
    {
        var document = await OpenDirty("a.txt");

        var unsaved = application.Services.GetRequiredService<IUnsavedDocuments>();

        Assert.Equal([document.SourcePath!], unsaved.UnsavedPaths);
    }
}
