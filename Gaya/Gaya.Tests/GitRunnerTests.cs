namespace Gaya.Tests;

/// <summary>The git process wrapper: missing git, bounded output, cancellation and the unsaved-documents default.</summary>
public sealed class GitRunnerTests
{
    static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A git that cannot start is a result with its reason, never an exception.</summary>
    [Fact]
    public async Task AMissingExecutableIsAResult()
    {
        var result = await new GitRunner("gaya-no-such-git-executable").RunAsync(Path.GetTempPath(), ["status"], Token);

        Assert.False(result.Started);
        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Error);
        var discovery = await GitDiscoverer.DiscoverAsync(new GitRunner("gaya-no-such-git-executable"), Path.GetTempPath(), Token);
        Assert.Equal(GitDiscoveryKind.GitMissing, discovery.Kind);
    }

    /// <summary>Output beyond the limit is read and dropped so a huge diff cannot fill memory or block git.</summary>
    [Fact]
    public async Task OutputIsBounded()
    {
        var result = await GitTestRepository.Runner.RunAsync(Path.GetTempPath(), ["--version"], Token, maxOutput: 5);

        Assert.True(result.Succeeded);
        Assert.True(result.OutputTruncated);
        Assert.Equal(5, result.Output.Length);
    }

    /// <summary>A token that is already cancelled starts nothing.</summary>
    [Fact]
    public async Task ACancelledTokenStartsNothing()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GitTestRepository.Runner.RunAsync(Path.GetTempPath(), ["--version"], cancelled.Token));
    }

    /// <summary>Cancelling kills git and what it started, and the call returns promptly instead of waiting for it.</summary>
    [Fact]
    public async Task CancellationKillsTheProcessTree()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var run = GitTestRepository.Runner.RunAsync(Path.GetTempPath(), ["-c", "alias.hang=!sleep 60", "hang"], cancel.Token);
        await Task.Delay(1500, Token);
        Assert.False(run.IsCompleted, "The alias should still be sleeping.");

        var watch = Stopwatch.StartNew();
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Cancellation took {watch.Elapsed}.");
    }

    /// <summary>A git that fails reports its message, which the client turns into an exception for the user.</summary>
    [Fact]
    public async Task FailuresCarryGitsMessage()
    {
        using var folder = new GitTestRepository(initialize: false);
        var client = new GitClient(GitTestRepository.Runner, folder.Root);

        var error = await Assert.ThrowsAsync<GitException>(() => client.StatusAsync(Token));

        Assert.Contains("not a git repository", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The default unsaved-documents service names the dirty documents that have a source file, and only those.</summary>
    [Fact]
    public void OpenDocumentsNameTheirUnsavedFiles()
    {
        static IWorkspaceDocument Document(bool dirty, string? path)
        {
            var document = Substitute.For<IWorkspaceDocument, IDocument>();
            document.IsDirty.Returns(dirty);
            document.SourcePath.Returns(path);
            return document;
        }

        var documents = Substitute.For<IDocumentService>();
        IDocument[] open = [
            (IDocument)Document(true, "a.cs"), (IDocument)Document(false, "b.cs"), (IDocument)Document(true, null),
            new DocumentInfo("scene", "scene", "Scene"),
        ];
        documents.Documents.Returns(open);

        Assert.Equal(["a.cs"], new OpenDocumentsUnsaved(documents).UnsavedPaths);
        Assert.Empty(new OpenDocumentsUnsaved(null).UnsavedPaths);
    }
}
