using System.Numerics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Tests;

/// <summary>Problems: the model gathers the diagnostics of the open documents, whatever fed them, and the panel and the
/// status item show and open them.</summary>
public sealed class ProblemsTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly HeadlessGui gui = new();

    public void Dispose()
    {
        gui.Dispose();
        folder.Dispose();
    }

    sealed class Workspace(string? root) : IWorkspaceContext
    {
        public string? RootPath { get; } = root;

        public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

        public event Action? Changed
        {
            add { }
            remove { }
        }
    }

    sealed class Fixed(params TextDiagnostic[] diagnostics) : IDiagnosticsProvider
    {
        public Task<IReadOnlyList<TextDiagnostic>> GetDiagnosticsAsync(
            TextSnapshot snapshot, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<TextDiagnostic>>(diagnostics);
    }

    ProblemsModel Model() => new(registry, new Workspace(folder.Root));

    TextWorkspaceDocument Open(string name, string text, params TextDiagnostic[] diagnostics)
    {
        folder.Write(name, text);
        var document = folder.Open(name, registry: registry);
        document.State.Language = document.State.Language with { Diagnostics = new Fixed(diagnostics) };
        return document;
    }

    static async Task SettleAsync(TextWorkspaceDocument document, int expected)
    {
        for (var i = 0; i < 400 && document.State.Diagnostics.Count != expected; i++)
        {
            document.State.Update(100.0 + i);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Equal(expected, document.State.Diagnostics.Count);
    }

    static TextDiagnostic Diagnostic(int start, DiagnosticSeverity severity, string message) =>
        new(start, 1, severity, message);

    /// <summary>Files are grouped and ordered by label, a file's problems by severity and place, hints are left out and
    /// the counts add up.</summary>
    [Fact]
    public async Task OpenDocumentsAreGroupedByFileWithCounts()
    {
        var b = Open("b.txt", "one\ntwo", Diagnostic(5, DiagnosticSeverity.Warning, "careful\nsecond line"),
            Diagnostic(0, DiagnosticSeverity.Information, "fyi"), Diagnostic(1, DiagnosticSeverity.Error, "broken"),
            Diagnostic(2, DiagnosticSeverity.Hint, "faint"));
        var a = Open("a.txt", "x", Diagnostic(0, DiagnosticSeverity.Error, "bad"));
        Open("clean.txt", "ok");
        await SettleAsync(b, 4);
        await SettleAsync(a, 1);
        var model = Model();

        model.Update();

        Assert.Equal(["a.txt", "b.txt"], model.Groups.Select(static group => group.Label));
        Assert.Equal((2, 1, 1, 3), (model.Errors, model.Warnings, model.Infos, model.DocumentCount));
        var problems = model.Groups[1].Problems;
        Assert.Equal(
            [("broken", 1, 2), ("careful", 2, 2), ("fyi", 1, 1)],
            problems.Select(static problem => (problem.Message, problem.Line, problem.Column)));
        Assert.Equal((1, 1), (model.Groups[1].Errors, model.Groups[1].Warnings));
    }

    /// <summary>Closing a document drops its group, and a new diagnostic list is picked up.</summary>
    [Fact]
    public async Task ChangesAndClosedDocumentsUpdateTheGroups()
    {
        var a = Open("a.txt", "x", Diagnostic(0, DiagnosticSeverity.Error, "bad"));
        await SettleAsync(a, 1);
        var model = Model();
        model.Update();
        var shown = model.Groups;
        model.Update();
        Assert.Same(shown, model.Groups);

        a.State.Language = a.State.Language with { Diagnostics = new Fixed() };
        a.State.RefreshDiagnostics();
        await SettleAsync(a, 0);
        model.Update();
        Assert.Empty(model.Groups);

        var b = Open("b.txt", "y", Diagnostic(0, DiagnosticSeverity.Warning, "careful"));
        await SettleAsync(b, 1);
        model.Update();
        Assert.Single(model.Groups);
        b.Dispose();
        model.Update();

        Assert.Empty(model.Groups);
        Assert.Equal((0, 0, 0, 1), (model.Errors, model.Warnings, model.Infos, model.DocumentCount));
    }

    /// <summary>The local JSON check feeds the same list as a language server does.</summary>
    [Fact]
    public async Task TheLocalJsonDiagnosticsAreIncluded()
    {
        folder.Write("bad.json", "{\"name\": }");
        var document = folder.Open("bad.json", registry: registry);
        for (var i = 0; i < 400 && document.State.Diagnostics.Count == 0; i++)
        {
            document.State.Update(100.0 + i);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        var model = Model();

        model.Update();

        var group = Assert.Single(model.Groups);
        Assert.Equal("bad.json", group.Label);
        Assert.Equal(DiagnosticSeverity.Error, group.Problems[0].Severity);
    }

    /// <summary>Files outside the workspace keep their full path, and the summary counts.</summary>
    [Fact]
    public async Task LabelsAndSummariesFollowTheWorkspace()
    {
        var a = Open("a.txt", "x", Diagnostic(0, DiagnosticSeverity.Error, "bad"));
        await SettleAsync(a, 1);
        var outside = new ProblemsModel(registry, new Workspace(Path.Combine(folder.Root, "elsewhere")));
        var none = new ProblemsModel(registry);
        outside.Update();
        none.Update();
        var model = Model();
        model.Update();

        Assert.Equal(folder.PathOf("a.txt"), outside.Groups.Single().Label);
        Assert.Equal(folder.PathOf("a.txt"), none.Groups.Single().Label);
        Assert.Equal("1 error, 0 warnings, 0 info in 1 file", ProblemsPanel.Summary(model));
        Assert.Equal("No problems", ProblemsPanel.Summary(new ProblemsModel(new OpenTextDocuments())));
        Assert.Equal(Icons.LogError, ProblemsPanel.IconOf(DiagnosticSeverity.Error));
        Assert.Equal(Icons.LogWarning, ProblemsPanel.IconOf(DiagnosticSeverity.Warning));
        Assert.Equal(Icons.LogInfo, ProblemsPanel.IconOf(DiagnosticSeverity.Information));
    }

    ISourceOpener Opener(bool opens = true)
    {
        var opener = Substitute.For<ISourceOpener>();
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(opens);
        return opener;
    }

    void ClickRow(ProblemsPanel panel, int row)
    {
        var rect = gui.Find($"treeview/row{row}")!.Rect;
        gui.Input.MoveTo(new Vector2(rect.X + rect.W - 20, rect.Y + rect.H / 2f));
        gui.Frame(panel.Render);
        gui.Input.Press(MouseButton.Left);
        gui.Frame(panel.Render);
        gui.Input.Release(MouseButton.Left);
        gui.Frame(panel.Render);
    }

    /// <summary>With no problems the panel says so; with problems a click on one opens its place, and a refusal is
    /// shown.</summary>
    [Fact]
    public async Task ThePanelListsProblemsAndOpensThem()
    {
        var opener = Opener();
        var panel = new ProblemsPanel(Model(), opener, NullLogger.Instance);
        gui.Frame(panel.Render);
        Assert.Null(gui.Find("gaya.text.problems/tree"));

        var a = Open("a.txt", "one\ntwo", Diagnostic(5, DiagnosticSeverity.Error, "bad"));
        await SettleAsync(a, 1);
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);
        Assert.NotNull(gui.Find("gaya.text.problems/tree"));
        ClickRow(panel, 0);
        _ = opener.DidNotReceive()
            .OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        ClickRow(panel, 1);

        _ = opener.Received(1).OpenAsync(folder.PathOf("a.txt"), 2, 2, Arg.Any<CancellationToken>());

        var refusing = new ProblemsPanel(Model(), Opener(opens: false), NullLogger.Instance);
        gui.Frame(refusing.Render);
        gui.Frame(refusing.Render);
        ClickRow(refusing, 1);
        gui.Frame(refusing.Render);
        Assert.NotNull(gui.Find("gaya.text.problems/error"));
    }

    /// <summary>The status item shows the counts once a document is open and opens the panel on a click.</summary>
    [Fact]
    public async Task TheStatusItemShowsCountsAndOpensThePanel()
    {
        var shell = Substitute.For<IShellHost>();
        var item = new ProblemsStatusItem(Model(), shell);
        gui.Frame(item.Render);
        Assert.NotNull(gui.Find("statusbar/problems"));

        var a = Open("a.txt", "x", Diagnostic(0, DiagnosticSeverity.Error, "bad"));
        await SettleAsync(a, 1);
        gui.Frame(item.Render);
        gui.Click(item.Render, "statusbar/problems");

        shell.Received().ShowPanel(ProblemsPanel.PanelId);
    }
}
