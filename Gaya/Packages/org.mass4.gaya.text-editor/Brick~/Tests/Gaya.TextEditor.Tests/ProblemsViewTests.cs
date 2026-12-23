using static Gaya.TextEditor.Tests.ProblemsFixtures;

namespace Gaya.TextEditor.Tests;

/// <summary>Problems: the rows the list shows for each grouping, and the text they copy as.</summary>
public sealed class ProblemsViewTests
{
    static readonly ProblemGroup[] Files =
    [
        Group("src/app/core/a.cs", Warning("The variable 'x' is unused", 5, "CS0168"), Error("broken", 9)),
        Group("src/app/core/b.cs", Warning("The variable 'y' is unused", 2, "CS0168"),
            Suggestion("simplify", 3, "IDE1")),
        Group("src/app/c.cs", Warning("The variable 'z' is unused", 1, "CS0168")),
    ];

    static List<string> Draw(ProblemsViewOptions options) => [.. ProblemsView.Build(Files, options)
        .Select(static row => $"{new string(' ', row.Depth)}{row.Label}|{row.Detail}")];

    [Fact]
    public void FilesShowTheirFolderAndCountsAndProblemsByUrgency()
    {
        var rows = Draw(new ProblemsViewOptions());

        Assert.Equal(
        [
            "a.cs|src/app/core  1 error, 1 warning", " broken|:9", " The variable 'x' is unused|:5",
            "b.cs|src/app/core  1 warning, 1 suggestion", " The variable 'y' is unused|:2", " simplify|:3",
            "c.cs|src/app  1 warning", " The variable 'z' is unused|:1",
        ], rows);
    }

    [Fact]
    public void FilterLeavesOutSeveritiesAndEmptyFiles()
    {
        var rows = Draw(new ProblemsViewOptions(Warnings: false, Suggestions: false));

        Assert.Equal(["a.cs|src/app/core  1 error", " broken|:9"], rows);
    }

    [Fact]
    public void TreeViewJoinsSingleChildFoldersWithCounts()
    {
        var rows = Draw(new ProblemsViewOptions(TreeView: true));

        Assert.Equal("src/app|1 error, 3 warnings, 1 suggestion", rows[0]);
        Assert.Equal(" core|1 error, 2 warnings, 1 suggestion", rows[1]);
        Assert.Equal("  a.cs|1 error, 1 warning", rows[2]);
        Assert.Contains(" c.cs|1 warning", rows);
    }

    [Fact]
    public void TreeViewListsFilesOutsideTheWorkspace()
    {
        var rows = ProblemsView.Build([Group("/a.cs", Error("x")), Group("/tmp/b.cs", Error("y"))],
            new ProblemsViewOptions(TreeView: true));

        Assert.Equal(["/tmp", "b.cs", "y", "a.cs", "x"], rows.Select(static row => row.Label));
    }

    [Fact]
    public void RulesShareATitleWithTheDifferingNamesLeftOut()
    {
        var rows = Draw(new ProblemsViewOptions(GroupBy: ProblemGrouping.Problem));

        Assert.Equal("broken|1 problem", rows[0]);
        var rule = rows.IndexOf("The variable '…' is unused|CS0168  3 problems");
        Assert.True(rule > 0);
        Assert.Equal(" a.cs|src/app/core  1 warning", rows[rule + 1]);
        Assert.Equal("  5:1|The variable 'x' is unused", rows[rule + 2]);
        Assert.Contains("simplify|IDE1  1 problem", rows);
        Assert.Contains("  3:1|", rows);
    }

    [Fact]
    public void RulesWithNothingInCommonAreNamedByTheirCode()
    {
        var rows = ProblemsView.Build([Group("a.cs", Warning("one", 1, "R1"), Warning("two", 2, "R1"))],
            new ProblemsViewOptions(GroupBy: ProblemGrouping.Problem));

        Assert.Equal(("R1", "2 problems"), (rows[0].Label, rows[0].Detail));
    }

    [Fact]
    public void SeveritiesComeAboveTheRules()
    {
        var rows = Draw(new ProblemsViewOptions(GroupBy: ProblemGrouping.Problem, BySeverity: true));

        Assert.Equal(["Errors|1 problem", "Warnings|3 problems", "Suggestions|1 problem"],
            rows.Where(static row => !row.StartsWith(' ')));
    }

    [Fact]
    public void IdsAreUniqueAndSurviveARebuild()
    {
        ProblemGroup[] twice = [Group("a.cs", Error("same"), Error("same"))];
        var first = ProblemsView.Build(twice, new ProblemsViewOptions());

        Assert.Equal(first.Count, first.Select(static row => row.Id).Distinct().Count());
        Assert.Equal(first.Select(static row => row.Id),
            ProblemsView.Build(twice, new ProblemsViewOptions()).Select(static row => row.Id));
    }

    [Fact]
    public void AGroupCopiesEverythingBelowItOnce()
    {
        var rows = ProblemsView.Build(Files, new ProblemsViewOptions());

        var entries = ProblemsText.Entries(rows, [rows[0].Id, rows[1].Id, rows[^1].Id]);

        Assert.Equal(
            string.Join(Environment.NewLine,
                "src/app/core/a.cs(9,1): error: broken",
                "src/app/core/a.cs(5,1): warning CS0168: The variable 'x' is unused",
                "src/app/c.cs(1,1): warning CS0168: The variable 'z' is unused"),
            ProblemsText.Format(entries));
        Assert.Equal("a.cs(3,1): info IDE1: simplify", ProblemsText.Format(
        [
            new ProblemEntry("/w/a.cs", "a.cs", Suggestion("simplify", 3, "IDE1")),
        ]));
    }
}
