namespace Turian.Tests;

/// <summary>Output's source links are opened through the host's source opener, at the logged line and column.</summary>
[Collection(SerialTests.Name)]
public sealed class OutputSourceLinkTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-output-links-").FullName;
    readonly BuildManager build = new(new AppSettings(), NullLogger.Instance);
    readonly ServiceProvider services = new ServiceCollection().BuildServiceProvider();
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly string script;

    /// <summary>Creates a script the log messages can point at.</summary>
    public OutputSourceLinkTests()
    {
        script = Path.Combine(root, "Game.cs");
        File.WriteAllText(script, string.Empty);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        build.Dispose();
        services.Dispose();
        Directory.Delete(root, recursive: true);
    }

    OutputPanel Panel(ISourceOpener? sourceOpener)
    {
        var play = new PlayModeService(Substitute.For<IPlaySceneHost>(), new AssetDatabase(), services,
            NullLogger.Instance);
        var settings = new OutputPanelSettings { ClearOnRecompile = false };
        return new OutputPanel(NullLogger.Instance, settings, new OutputLogBridge(settings, play, build),
            new SettingsService(), Substitute.For<IFocusTracker>(), new StudioLocalization(), sourceOpener: sourceOpener);
    }

    static void Open(OutputPanel panel, string message) =>
        typeof(OutputPanel).GetMethod("OpenSourceMessage", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(panel, [message]);

    /// <summary>A message with a line and column hands the file and both numbers to the opener.</summary>
    [Fact]
    public void ALinkOpensTheFileAtTheLoggedPosition()
    {
        Open(Panel(opener), $"{script}(7,3): error CS1002");

        _ = opener.Received(1).OpenAsync(script, 7, 3, CancellationToken.None);
    }

    /// <summary>A message with a line only asks for no column.</summary>
    [Fact]
    public void ALinkWithoutAColumnAsksForNone()
    {
        Open(Panel(opener), $"{script}(12): warning");

        _ = opener.Received(1).OpenAsync(script, 12, 0, CancellationToken.None);
    }

    /// <summary>A message that names a file that is not there never reaches the opener.</summary>
    [Fact]
    public void AMissingFileIsNotOpened()
    {
        Open(Panel(opener), Path.Combine(root, "Missing.cs") + "(7): error");

        _ = opener.DidNotReceiveWithAnyArgs().OpenAsync(default!, default, default, TestContext.Current.CancellationToken);
    }

    /// <summary>A message without a source location opens nothing.</summary>
    [Fact]
    public void AMessageWithoutALocationIsNotOpened()
    {
        Open(Panel(opener), "nothing to open here");

        _ = opener.DidNotReceiveWithAnyArgs().OpenAsync(default!, default, default, TestContext.Current.CancellationToken);
    }
}
