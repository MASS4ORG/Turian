using System.Numerics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using static Gaya.TextEditor.Tests.ProblemsFixtures;

namespace Gaya.TextEditor.Tests;

/// <summary>Problems: the panel and the status item, driven by mouse and keyboard.</summary>
public sealed class ProblemsPanelTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly HeadlessGui gui = new();
    readonly Source source = new();
    readonly FakeNotifications notifications = new();
    readonly ProblemsSettings settings = new();
    readonly IEditorSettings store = Substitute.For<IEditorSettings>();
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly ProblemAnalysis analysis;
    readonly ProblemsModel model;
    readonly FakeRun run = new(null);
    readonly BuildProblems compiler;
    Uri? browsed;

    public ProblemsPanelTests()
    {
        var workspace = new Workspace(folder.Root);
        analysis = new ProblemAnalysis(source, new Inline(), workspace);
        model = new ProblemsModel(new OpenTextDocuments(), workspace, analysis);
        compiler = new BuildProblems(new FakeRuns(run), workspace);
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(true);
    }

    public void Dispose()
    {
        gui.Dispose();
        folder.Dispose();
    }

    ProblemsPanel Panel() => new(model, opener, NullLogger.Instance, settings, store, notifications,
        browse: uri => browsed = uri, compiler: compiler);

    void Analyze()
    {
        folder.Write("a.txt", "one\ntwo words\n");
        analysis.Start();
        source.Result.SetResult(
        [
            new FileProblems(folder.PathOf("a.txt"),
            [
                Error("bad", 2, "E1") with { HelpLink = "https://example.com/e1" },
                Warning("careful", 1),
            ]),
        ]);
    }

    void Frames(ProblemsPanel panel, int count = 2)
    {
        for (var i = 0; i < count; i++)
        {
            gui.Frame(panel.Render);
        }
    }

    void ShowSolution(ProblemsPanel panel) => ShowTab(panel, ProblemScope.Solution);

    void ShowTab(ProblemsPanel panel, ProblemScope scope)
    {
        Frames(panel);
        var tabs = gui.Find("gaya.text.problems/tabs")!;
        var bar = Nodes(tabs).First(static node => node.Children.Count == 3);
        var rect = bar.Children[(int)scope].Rect;
        gui.Input.MoveTo(new Vector2(rect.X + rect.W / 2f, rect.Y + rect.H / 2f));
        Frames(panel, 1);
        gui.Input.Press(MouseButton.Left);
        Frames(panel, 1);
        gui.Input.Release(MouseButton.Left);
        Frames(panel);
    }

    static IEnumerable<LayoutNode> Nodes(LayoutNode node) => node.Children.SelectMany(Nodes).Prepend(node);

    void PointAtRow(ProblemsPanel panel, int row)
    {
        var rect = gui.Find($"treeview/row{row}")!.Rect;
        gui.Input.MoveTo(new Vector2(rect.X + rect.W - 20, rect.Y + rect.H / 2f));
        Frames(panel, 1);
    }

    void Press(ProblemsPanel panel, MouseButton button = MouseButton.Left)
    {
        gui.Input.Press(button);
        Frames(panel, 1);
        gui.Input.Release(button);
        Frames(panel, 1);
    }

    static List<string> Labels(ProblemsPanel panel) => [.. panel.Rows.Select(static row => row.Label)];

    [Fact]
    public void WithoutProblemsThereIsNoListAndNoText()
    {
        var panel = Panel();

        Frames(panel);

        Assert.Null(gui.Find("gaya.text.problems/tree"));
        Assert.Equal(0, source.Runs);
    }

    [Fact]
    public void TheSolutionTabStartsTheAnalysisAndListsItsResults()
    {
        var panel = Panel();

        ShowSolution(panel);
        Assert.Equal(1, source.Runs);
        source.Result.SetResult([new FileProblems(folder.PathOf("a.txt"), [Error("bad")])]);
        Frames(panel);

        Assert.Equal(["a.txt", "bad"], Labels(panel));
    }

    [Fact]
    public void TheBuildTabListsWhatTheBuildPrintedAndOpensIt()
    {
        run.Lines.Add("a.c:2:5: error: bad");
        var panel = Panel();
        ShowTab(panel, ProblemScope.Build);
        Assert.Equal(["a.c", "bad"], Labels(panel));
        Assert.Null(gui.Find("gaya.text.problems/analyze"));

        PointAtRow(panel, 1);
        Press(panel);
        Press(panel);

        _ = opener.Received(1).OpenAsync(folder.PathOf("a.c"), 2, 5, Arg.Any<CancellationToken>());
        Assert.Equal(0, source.Runs);
    }

    [Fact]
    public void ADoubleClickOpensAProblemAndASingleClickDoesNot()
    {
        Analyze();
        var panel = Panel();
        ShowSolution(panel);

        PointAtRow(panel, 1);
        Press(panel);
        _ = opener.DidNotReceive()
            .OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        Press(panel);

        _ = opener.Received(1).OpenAsync(folder.PathOf("a.txt"), 2, 1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ARefusedOpenIsAToast()
    {
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(false);
        Analyze();
        var panel = Panel();
        ShowSolution(panel);

        PointAtRow(panel, 1);
        Press(panel);
        Press(panel);
        Frames(panel);

        Assert.Equal("The file could not be opened.", Assert.Single(notifications.Shown));
    }

    [Fact]
    public void FiltersGroupingAndDetailsFollowTheSettings()
    {
        Analyze();
        var panel = Panel();
        ShowSolution(panel);
        Assert.Equal(["a.txt", "bad", "careful"], Labels(panel));

        settings.ShowErrors = false;
        Frames(panel);
        Assert.Equal(["a.txt", "careful"], Labels(panel));
        settings.ShowErrors = true;
        settings.GroupBy = ProblemGrouping.Problem;
        settings.Details = true;
        Frames(panel);
        panel.Tree.SetSelection([panel.Rows[2].Id], panel.Rows[2].Id);
        // The file is read on the thread pool, which a busy runner can delay past any number of frames.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (gui.Find("gaya.text.problems/code/editor") is null && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(5);
            Frames(panel, 1);
        }

        Assert.NotNull(gui.Find("gaya.text.problems/code/editor"));
    }

    [Fact]
    public void TheDetailsButtonTogglesAndIsSaved()
    {
        var panel = Panel();
        Frames(panel);

        gui.Click(panel.Render, "gaya.text.problems/toggleDetails");

        Assert.True(settings.Details);
        store.Received().NotifyChanged(ProblemsSettings.PageId);
    }

    [Fact]
    public void TheHeaderMenuChangesAndSavesTheOptions()
    {
        var panel = Panel();
        void Draw(Gui surface) => panel.RenderHeader(surface, default);
        gui.Frame(Draw);
        gui.Frame(Draw);

        gui.Click(Draw, "gaya.text.problems/options");
        gui.Frame(Draw);
        gui.Click(Draw, "gaya.text.problems/options/tree");
        gui.Frame(Draw);

        Assert.True(settings.TreeView);
        store.Received().NotifyChanged(ProblemsSettings.PageId);
    }

    [Fact]
    public void CtrlCCopiesTheSelectedRows()
    {
        Analyze();
        var panel = Panel();
        ShowSolution(panel);
        PointAtRow(panel, 0);
        Press(panel);
        Frames(panel);

        gui.Input.PressKey(KeyboardKey.LeftControl);
        gui.Input.PressKey(KeyboardKey.C);
        Frames(panel, 1);

        Assert.Equal(string.Join(Environment.NewLine,
            "a.txt(2,1): error E1: bad", "a.txt(1,1): warning: careful"), gui.Input.GetClipboardText());
    }

    // The items are internal to the menu, so the test reads them the way the menu draws them.
    List<FlyoutItem> MenuItems(ProblemsPanel panel)
    {
        var menu = new ContextMenuBuilder();
        panel.BuildMenu(gui.Gui, menu);
        return (List<FlyoutItem>)typeof(ContextMenuBuilder)
            .GetField("Items", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(menu)!;
    }

    void Choose(ProblemsPanel panel, string label) =>
        MenuItems(panel).Single(item => !item.IsSeparator && item.Content.Label == label).Action!();

    [Fact]
    public void ARightClickSelectsTheRowAndTheMenuActsOnIt()
    {
        Analyze();
        var panel = Panel();
        ShowSolution(panel);
        PointAtRow(panel, 1);
        Press(panel, MouseButton.Right);
        Assert.Equal(panel.Rows[1].Id, panel.Tree.SelectedId);

        Choose(panel, "Copy Message");
        Assert.Equal("bad", gui.Input.GetClipboardText());
        Choose(panel, "Copy Path");
        Assert.Equal(folder.PathOf("a.txt"), gui.Input.GetClipboardText());
        Choose(panel, "Copy");
        Assert.Equal("a.txt(2,1): error E1: bad", gui.Input.GetClipboardText());
        Choose(panel, "Copy All");
        Assert.Contains("careful", gui.Input.GetClipboardText(), StringComparison.Ordinal);
        Choose(panel, "Open");
        Choose(panel, "Open rule help");

        _ = opener.Received(1).OpenAsync(folder.PathOf("a.txt"), 2, 1, Arg.Any<CancellationToken>());
        Assert.Equal(new Uri("https://example.com/e1"), browsed);
    }

    [Fact]
    public void TheStatusItemIsEmptyUntilThereIsSomethingAndOpensThePanel()
    {
        var shell = Substitute.For<IShellHost>();
        var item = new ProblemsStatusItem(model, shell);
        gui.Frame(item.Render);
        Assert.Empty(gui.Find("statusbar/problems")!.Children);

        Analyze();
        gui.Frame(item.Render);
        Assert.NotEmpty(gui.Find("statusbar/problems")!.Children);
        gui.Click(item.Render, "statusbar/problems");

        shell.Received().ShowPanel(ProblemsPanel.PanelId);
    }

    [Fact]
    public void SeveritiesHaveTheirIcons() => Assert.Equal(
        [Icons.LogError, Icons.LogWarning, Icons.LogSuggestion],
        new[] { DiagnosticSeverity.Error, DiagnosticSeverity.Warning, DiagnosticSeverity.Information }
            .Select(ProblemsPanel.IconOf));
}
