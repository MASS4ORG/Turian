using static Gaya.TextEditor.Tests.ProblemsFixtures;

namespace Gaya.TextEditor.Tests;

/// <summary>Problems read from what a build printed.</summary>
public sealed class BuildProblemsTests
{
    const string Project = "/w/App/App.csproj";

    [Theory]
    [InlineData("/w/App/Program.cs(3,9): error CS1002: ; expected [/w/App/App.csproj]",
        "/w/App/Program.cs", 3, 9, DiagnosticSeverity.Error, "CS1002", "; expected")]
    [InlineData("  3>/w/App/a.cs(1,2,1,5): warning CA1822: Member 'M' can be static [/w/App/App.csproj::TargetFramework=net9.0]",
        "/w/App/a.cs", 1, 2, DiagnosticSeverity.Warning, "CA1822", "Member 'M' can be static")]
    [InlineData("Program Files (x86)/a.cs(7): message : note to self [/w/App/App.csproj]",
        "/w/App/Program Files (x86)/a.cs", 7, 1, DiagnosticSeverity.Information, "", "note to self")]
    [InlineData("    /w/App/App.csproj : error NU1101: Unable to find package Foo. No packages exist with this id in source(s): nuget.org [/w/App.sln]",
        "/w/App/App.csproj", 1, 1, DiagnosticSeverity.Error, "NU1101",
        "Unable to find package Foo. No packages exist with this id in source(s): nuget.org")]
    [InlineData("CSC : error CS2001: Source file 'x.cs' could not be found. [/w/App/App.csproj]",
        Project, 1, 1, DiagnosticSeverity.Error, "CS2001", "Source file 'x.cs' could not be found.")]
    [InlineData("src/app.ts(4,7): error TS2322: Type 'string' is not assignable to type 'number'.",
        "/base/src/app.ts", 4, 7, DiagnosticSeverity.Error, "TS2322",
        "Type 'string' is not assignable to type 'number'.")]
    [InlineData("src/app.ts:4:7 - error TS2322: Type 'string' is not assignable to type 'number'.",
        "/base/src/app.ts", 4, 7, DiagnosticSeverity.Error, "TS2322",
        "Type 'string' is not assignable to type 'number'.")]
    [InlineData("main.c:3:5: warning: unused variable 'x' [-Wunused-variable]",
        "/base/main.c", 3, 5, DiagnosticSeverity.Warning, "", "unused variable 'x' [-Wunused-variable]")]
    [InlineData("../inc/a.h:1:10: fatal error: 'b.h' file not found",
        "/inc/a.h", 1, 10, DiagnosticSeverity.Error, "", "'b.h' file not found")]
    [InlineData("main.cpp:8:3: note: candidate function not viable",
        "/base/main.cpp", 8, 3, DiagnosticSeverity.Information, "", "candidate function not viable")]
    [InlineData(@"C:\w\a.cs(2,3): error CS0103: nope [C:\w\a.csproj]",
        @"C:\w\a.cs", 2, 3, DiagnosticSeverity.Error, "CS0103", "nope")]
    public void ReadsAProblemFromALine(string line, string path, int row, int column, DiagnosticSeverity severity,
        string code, string message)
    {
        var (found, problem) = Assert.NotNull(BuildOutputParser.Parse(line, "/base"));

        // The expected paths are written the Unix way, which Windows resolves onto its current drive.
        Assert.Equal(Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : path, found);
        Assert.Equal(new Problem(severity, message, row, column) { Code = code }, problem);
    }

    [Theory]
    [InlineData("Build failed with 2 error(s) and 1 warning(s) in 3.4s")]
    [InlineData("    0 Error(s)")]
    [InlineData("12:30:15: error: connection refused")]
    [InlineData("2026-12-24 12:30:15: warning: disk almost full")]
    [InlineData("   at App.Program.Main(String[] args) in /w/App/Program.cs:line 12")]
    [InlineData("MSBUILD : error MSB1009: Project file does not exist.")]
    [InlineData("error: something went wrong")]
    [InlineData("")]
    public void IgnoresOtherLines(string line) => Assert.Null(BuildOutputParser.Parse(line, "/base"));

    [Fact]
    public void IgnoresVeryLongLines() => Assert.Null(BuildOutputParser.Parse(
        "a.c:1:1: error: " + new string('x', 5_000), "/base"));

    [Fact]
    public void ReadsOnlyNewLinesAndListsAProblemOnce()
    {
        var run = new FakeRun("/w");
        var build = new BuildProblems(new FakeRuns(run), new Workspace("/w"));
        build.Update();
        var empty = build.Version;

        run.Lines.Add("b.c:2:1: warning: careful");
        run.Lines.Add("a.c:1:1: error: bad");
        build.Update();
        run.Lines.Add("a.c:1:1: error: bad");
        build.Update();
        var listed = build.Version;
        build.Update();

        Assert.Equal(["a.c", "b.c"], build.Groups.Select(static group => group.Label));
        Assert.Equal(new ProblemCounts(1, 1, 0), build.Counts);
        Assert.Equal(empty + 1, listed);
        Assert.Equal(listed, build.Version);
        Assert.Equal([0, 0, 2, 3], run.Reads);
    }

    [Fact]
    public void ANewRunStartsAnEmptyList()
    {
        var first = new FakeRun(null);
        first.Lines.Add("a.c:1:1: error: bad");
        var runs = new FakeRuns(first);
        var build = new BuildProblems(runs, new Workspace("/w"));
        build.Update();
        Assert.Equal(Path.GetFullPath("/w/a.c"), Assert.Single(build.Groups).Path);

        runs.Latest = [new FakeRun("/w")];
        build.Update();

        Assert.Empty(build.Groups);
        Assert.Equal(0, build.Counts.Total);
    }

    [Fact]
    public void AHostWithoutTasksListsNothing()
    {
        var build = new BuildProblems();

        build.Update();

        Assert.Empty(build.Groups);
    }
}
