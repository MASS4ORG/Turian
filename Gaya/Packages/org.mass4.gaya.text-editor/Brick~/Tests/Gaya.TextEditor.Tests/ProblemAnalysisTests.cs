using static Gaya.TextEditor.Tests.ProblemsFixtures;

namespace Gaya.TextEditor.Tests;

/// <summary>Problems: the analysis of the workspace runs once at a time and keeps what finished.</summary>
public sealed class ProblemAnalysisTests
{
    readonly Source source = new();
    readonly Inline tasks = new();
    readonly Workspace workspace = new("/w/project");
    readonly FakeNotifications notifications = new();

    ProblemAnalysis Analysis() => new(source, tasks, workspace, notifications);

    static FileProblems[] Found => [new("/w/project/a.cs", [Error("bad")])];

    [Fact]
    public void RunsOnceAndTakesOverTheResult()
    {
        var analysis = Analysis();

        analysis.Start();
        analysis.Start();
        Assert.Equal((1, AnalysisState.Running, "Checking 50%"), (source.Runs, analysis.State, analysis.Progress));
        Assert.Equal(["Analyze project"], tasks.Labels);
        source.Result.SetResult(Found);
        analysis.Update();

        Assert.Equal((AnalysisState.Done, true, 1), (analysis.State, analysis.HasResults, analysis.Results.Count));
    }

    [Fact]
    public void StoppingAndFailingKeepTheEarlierResults()
    {
        var analysis = Analysis();
        analysis.Start();
        source.Result.SetResult(Found);
        analysis.Update();

        analysis.Start();
        analysis.Stop();
        Assert.True(source.Cancellation.IsCancellationRequested);
        source.Result.SetResult([]);
        analysis.Update();
        Assert.Equal((AnalysisState.Done, 1), (analysis.State, analysis.Results.Count));

        analysis.Start();
        source.Result.SetException(new InvalidOperationException("no server"));
        analysis.Update();

        Assert.Equal((AnalysisState.Failed, 1), (analysis.State, analysis.Results.Count));
        Assert.Contains("no server", Assert.Single(notifications.Shown));
    }

    [Fact]
    public void AnotherWorkspaceDropsTheRunAndTheResults()
    {
        var analysis = Analysis();
        analysis.Start();
        source.Result.SetResult(Found);
        analysis.Update();
        analysis.Start();
        var late = source.Result;

        workspace.RootPath = "/w/other";
        analysis.Update();
        Assert.True(source.Cancellation.IsCancellationRequested);
        late.SetResult(Found);
        analysis.Update();

        Assert.Equal((AnalysisState.Idle, false, 0, false),
            (analysis.State, analysis.HasResults, analysis.Results.Count, analysis.Requested));
    }

    [Fact]
    public void TheAutomaticStartRunsOncePerWorkspace()
    {
        var analysis = new ProblemAnalysis(source, new Inline(), workspace);
        analysis.StartOnce();
        Assert.Equal(AnalysisState.Running, analysis.State);

        analysis.Stop();
        analysis.StartOnce();
        Assert.Equal(AnalysisState.Idle, analysis.State);

        workspace.RootPath = Path.Combine(Path.GetTempPath(), "another-folder");
        analysis.StartOnce();
        Assert.Equal(AnalysisState.Running, analysis.State);
    }

    [Fact]
    public void NothingStartsWithoutASourceThatCan()
    {
        source.CanAnalyze = false;
        var analysis = Analysis();
        analysis.Start();
        new ProblemAnalysis().Start();

        Assert.Equal((0, AnalysisState.Idle), (source.Runs, analysis.State));
    }

    [Fact]
    public async Task WithoutBackgroundTasksItRunsOnTheThreadPool()
    {
        var analysis = new ProblemAnalysis(source, workspace: workspace);
        analysis.Start();
        for (var i = 0; i < 400 && source.Runs == 0; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        source.Result.SetResult(Found);
        for (var i = 0; i < 400 && analysis.State == AnalysisState.Running; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            analysis.Update();
        }

        Assert.Equal(AnalysisState.Done, analysis.State);
    }
}
