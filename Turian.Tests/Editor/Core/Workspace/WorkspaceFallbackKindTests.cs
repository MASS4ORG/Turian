namespace Turian.Tests.Editor;

/// <summary>A fallback document kind takes only what no other kind or studio editor opens.</summary>
[Collection(SerialTests.Name)]
public sealed class WorkspaceFallbackKindTests : IDisposable
{
    readonly DocumentProject project = new(liveKinds: true);
    readonly FakeDocumentKind text = new() { Id = "test.text", Extension = "", IsFallback = true };

    AssetWorkspace Workspace => project.Workspace;

    /// <summary>The fallback kind is registered first, ahead of any dedicated one.</summary>
    public WorkspaceFallbackKindTests() => project.Registry.Add(text);

    /// <inheritdoc />
    public void Dispose() => project.Dispose();

    /// <summary>A dedicated kind wins over a fallback registered before it, only while it is there.</summary>
    [Fact]
    public void DedicatedKindsAreAskedFirst()
    {
        var (path, _) = project.Source("menu.ui");
        var registration = project.Registry.Add(new FakeDocumentKind { Extension = ".ui" });
        Assert.Equal(FakeDocumentKind.KindId, Workspace.KindFor(path)!.Id);

        registration.Dispose();

        Assert.Same(text, Workspace.KindFor(path));
    }

    /// <summary>Text-based files the studio or another program edits are not the fallback's.</summary>
    [Theory]
    [InlineData("Level.prefab")]
    [InlineData("Wall.material")]
    [InlineData("Puzzle.dataasset")]
    [InlineData("Bottle.gltf")]
    [InlineData("Wall.png")]
    public void TheFallbackIsRefusedForStudioAndModelFiles(string name) =>
        Assert.Null(Workspace.KindFor(project.Source(name).Path));

    /// <summary>Code, text, UI sources and files of no known type are.</summary>
    [Theory]
    [InlineData("Config.yaml")]
    [InlineData("Dockerfile")]
    [InlineData("Player.cs")]
    [InlineData("notes.txt")]
    [InlineData("Menu.ui")]
    [InlineData("Menu.pss")]
    public void TheFallbackTakesTheRest(string name)
    {
        var (path, _) = project.Source(name);

        Assert.Same(text, Workspace.KindFor(path));
        Assert.NotNull(Workspace.Open(path)!.Document);
    }
}
