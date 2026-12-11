namespace Gaya.Tests;

public sealed partial class StudioBricksTests
{
    /// <summary>Runs each task at once on the calling thread and remembers the names it was given.</summary>
    sealed class NamingRunner : IBrickTaskRunner
    {
        public List<string> Labels { get; } = [];

        /// <inheritdoc />
        public Task<bool> RunAsync(string label, Action work)
        {
            Labels.Add(label);
            try
            {
                work();
                return Task.FromResult(true);
            }
            catch (PackageException)
            {
                return Task.FromResult(false);
            }
        }
    }

    /// <summary>The panel draws its labels, tooltips and groups through the shell language, and tasks are named in it.</summary>
    [Fact]
    public async Task PanelAndTaskNamesGoThroughTheShellLanguage()
    {
        var shell = new RecordingShell(new Dictionary<string, string> { ["Open a project first."] = "Abra um projeto primeiro." });
        var runner = new NamingRunner();
        var controller = new BricksController(studio, null, runner, localization: shell);
        using var frame = new PanelFrame(new BricksPanel(controller));
        frame.Draw();

        Assert.True(await controller.AddFromSourceAsync(Source("sunset")));
        frame.Draw();

        Assert.Contains($"Add brick from {{0}}|{Source("sunset")}", runner.Labels);
        Assert.Contains("Restore refreshed bricks", runner.Labels);
        string[] drawn =
        [
            "Bricks", "Registries", "Studio", "Project", "All", "Installed", "Available", "Updates", "Built-in", "Everything",
            "Search bricks", "In use", "{0} ({1})",
            "Add a brick by name, from a git repository, a folder or a .brick file.",
        ];
        Assert.All(drawn, text => Assert.Contains(text, shell.Sources));

        controller.Scope = BrickScope.Project;
        Assert.False(await controller.InstallAsync("x", null));
        Assert.Equal("Abra um projeto primeiro.", controller.Error);
        Assert.Contains("Install brick {0}", shell.Sources);
    }

    /// <summary>A staged change, its summary and a waiting-changes count are phrased by the shell language.</summary>
    [Fact]
    public void PendingChangesAreDescribedInTheShellLanguage()
    {
        var shell = new RecordingShell();
        var disable = new BrickChange(BrickChangeKind.Disable, "a", BrickScope.Studio) { From = "1.0.0" };
        var follower = new BrickChange(BrickChangeKind.Disable, "b", BrickScope.Studio) { From = "1.0.0", Because = "a" };

        Assert.Equal("a: 1.0.0 → disabled in Studio", new BrickChange(BrickChangeKind.Disable, "a", BrickScope.Studio)
        { From = "1.0.0" }.Description);
        Assert.StartsWith("{0}; also disables {1}|", BricksPanel.Summary([disable, follower], shell), StringComparison.Ordinal);
        Assert.StartsWith("{0, plural, one {# change waiting} other {# changes waiting}}|2",
            BricksPanel.Summary([disable, disable with { Id = "c" }], shell), StringComparison.Ordinal);
        Assert.Contains("disabled", shell.Sources);
        Assert.Contains("{0}: {1} in Studio", shell.Sources);
        Assert.Equal("2 changes waiting", BricksPanel.Summary([disable, disable with { Id = "c" }]));
        Assert.Equal("1 change waiting", BricksPanel.Summary([follower]));
    }
}
