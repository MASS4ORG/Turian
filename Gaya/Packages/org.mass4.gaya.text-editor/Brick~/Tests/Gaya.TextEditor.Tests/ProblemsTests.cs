using static Gaya.TextEditor.Tests.ProblemsFixtures;

namespace Gaya.TextEditor.Tests;

/// <summary>Problems: the live diagnostics of the open documents are merged over the analysis results.</summary>
public sealed class ProblemsTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly Source source = new();

    public void Dispose() => folder.Dispose();

    sealed class Fixed(params TextDiagnostic[] diagnostics) : IDiagnosticsProvider
    {
        public Task<IReadOnlyList<TextDiagnostic>> GetDiagnosticsAsync(
            TextSnapshot snapshot, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<TextDiagnostic>>(diagnostics);
    }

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

    ProblemAnalysis Analyzed(Workspace workspace, params (string Name, Problem[] Problems)[] files)
    {
        var analysis = new ProblemAnalysis(source, new Inline(), workspace);
        analysis.Start();
        source.Result.SetResult([.. files.Select(file => new FileProblems(folder.PathOf(file.Name), file.Problems))]);
        analysis.Update();
        return analysis;
    }

    [Fact]
    public async Task OpenDocumentsAreGroupedByFileWithCodesAndWithoutHints()
    {
        var b = Open("b.txt", "one\ntwo",
            Diagnostic(5, DiagnosticSeverity.Warning, "careful (W1)\nsecond line") with
            {
                Code = "W1",
                HelpLink = "https://example.com/w1",
            },
            Diagnostic(0, DiagnosticSeverity.Information, "fyi"), Diagnostic(1, DiagnosticSeverity.Error, "broken"),
            Diagnostic(2, DiagnosticSeverity.Hint, "faint"));
        var a = Open("a.txt", "x", Diagnostic(0, DiagnosticSeverity.Error, "bad"));
        Open("clean.txt", "ok");
        await SettleAsync(b, 4);
        await SettleAsync(a, 1);
        var model = new ProblemsModel(registry, new Workspace(folder.Root), active: () => b);

        model.Update();

        Assert.Equal(["a.txt", "b.txt"], model.Groups.Select(static group => group.Label));
        Assert.Equal((new ProblemCounts(2, 1, 1), 3), (model.Counts, model.DocumentCount));
        var problems = model.Groups[1].Problems;
        Assert.Equal([("broken", 1, 2), ("careful", 2, 2), ("fyi", 1, 1)],
            problems.Select(static problem => (problem.Message, problem.Line, problem.Column)));
        Assert.Equal(("W1", "https://example.com/w1"), (problems[1].Code, problems[1].HelpLink));
        Assert.Equal("b.txt", model.ActiveFile?.Label);
    }

    [Fact]
    public void UnansweredDocumentsKeepTheAnalysisResults()
    {
        var workspace = new Workspace(folder.Root);
        folder.Write("a.txt", "x");
        var analysis = Analyzed(workspace, ("a.txt", [Error("stored")]), ("closed.txt", [Warning("other")]));
        var document = folder.Open("a.txt", registry: registry);
        var model = new ProblemsModel(registry, workspace, analysis, () => document);

        model.Update();

        Assert.Equal(["a.txt", "closed.txt"], model.Groups.Select(static group => group.Label));
        Assert.Equal("stored", model.ActiveFile?.Problems[0].Message);
    }

    [Fact]
    public async Task FixingTheLastProblemRemovesTheFileAndClosingStoresTheLiveResult()
    {
        var workspace = new Workspace(folder.Root);
        var document = Open("a.txt", "x", Diagnostic(0, DiagnosticSeverity.Error, "live"));
        var analysis = Analyzed(workspace, ("a.txt", [Error("stored")]));
        var model = new ProblemsModel(registry, workspace, analysis);
        await SettleAsync(document, 1);
        model.Update();
        Assert.Equal("live", Assert.Single(model.Groups).Problems[0].Message);
        var shown = model.Groups;
        model.Update();
        Assert.Same(shown, model.Groups);

        document.State.Language = document.State.Language with { Diagnostics = new Fixed() };
        await SettleAsync(document, 0);
        model.Update();
        Assert.Empty(model.Groups);
        document.Dispose();
        model.Update();

        Assert.Empty(model.Groups);
        Assert.Empty(analysis.Results);
    }

    [Fact]
    public void ADirtyDocumentClosedKeepsTheStoredResult()
    {
        var workspace = new Workspace(folder.Root);
        folder.Write("a.txt", "x");
        var analysis = Analyzed(workspace, ("a.txt", [Error("stored")]));
        var document = folder.Open("a.txt", registry: registry);
        var model = new ProblemsModel(registry, workspace, analysis);
        TestFolder.TypeAtEnd(document, "y");
        model.Update();
        Assert.Empty(model.Groups);

        document.Dispose();
        model.Update();

        Assert.Equal("stored", Assert.Single(model.Groups).Problems[0].Message);
    }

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

        var model = new ProblemsModel(registry);
        model.Update();

        var group = Assert.Single(model.Groups);
        Assert.Equal(folder.PathOf("bad.json"), group.Label);
        Assert.Equal(DiagnosticSeverity.Error, group.Problems[0].Severity);
    }
}
