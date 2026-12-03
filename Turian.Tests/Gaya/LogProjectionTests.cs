namespace Turian.Tests;

/// <summary>Verifies incremental projection updates across appends, retention, and filter changes.</summary>
[Collection(SerialTests.Name)]
public class LogProjectionTests
{
    static readonly LogProjectionOptions Options = new("", true, true, true, true, null, true);

    /// <summary>Head eviction and a matching append update a collapsed run without replacing its stable range.</summary>
    [Fact]
    public void AppendsAndEvictionsUpdateTheCollapsedRun()
    {
        var projection = new LogProjection();
        projection.Update(new LogBufferChanges(
            [Line(1), Line(2), Line(3)], 1, 3, 0, 0, true, 0), Options);

        projection.Update(new LogBufferChanges([Line(4)], 2, 4, 0, 1, false, 1), Options);

        var row = Assert.Single(projection.Rows);
        Assert.Equal(3, row.Count);
        Assert.Equal(2, row.Id);
        Assert.Equal(4, row.EndId);
        Assert.Equal(0, projection.RemovedLeadingRows);
        Assert.Equal(3, projection.Counts.Warnings);
    }

    /// <summary>A filter change rebuilds rows from retained records when the stream itself has not changed.</summary>
    [Fact]
    public void FilterChangesReprojectRetainedEvents()
    {
        var projection = new LogProjection();
        projection.Update(new LogBufferChanges([Line(1), Line(2, "Other")], 1, 2, 0, 0, true, 0), Options);

        projection.Update(new LogBufferChanges([], 1, 2, 0, 0, false, 0), Options with { Filter = "category:Other" });

        Assert.Equal(2, Assert.Single(projection.Rows).Id);
        Assert.Equal(0, projection.FirstChangedRow);
    }

    /// <summary>A bare multiword filter keeps substring matching on rendered messages.</summary>
    [Fact]
    public void BareFilterMatchesMultiwordMessageText()
    {
        var rows = LogView.Project([Line(1) with { Text = "Loading active scene" }], "active scene",
            true, true, true, collapse: false);

        Assert.Single(rows);
    }

    /// <summary>Category filters accept quoted values with spaces and ignore case.</summary>
    [Fact]
    public void CategoryFilterMatchesQuotedCategory()
    {
        var rows = LogView.Project([Line(1, "Project Session")], "CATEGORY:\"project session\"",
            true, true, true, collapse: false);

        Assert.Single(rows);
    }

    /// <summary>Source filters match caller files and captured exception frame files.</summary>
    [Theory]
    [InlineData("/repo/Editor/Caller.cs", null, "caller.cs")]
    [InlineData(null, "/repo/Game/Scene.cs", "scene.cs")]
    public void SourceFilterMatchesCallerOrExceptionFrame(string? caller, string? frame, string search)
    {
        var line = Line(1) with
        {
            SourceFile = caller,
            ExceptionFrames = frame is null ? [] : [new LogExceptionFrame("Load", frame, 4, 2)],
        };

        var rows = LogView.Project([line], $"source:\"{search}\"", true, true, true, collapse: false);

        Assert.Single(rows);
    }

    /// <summary>Leading category and source qualifiers can combine with a remaining message search.</summary>
    [Fact]
    public void QualifiedFiltersCombineInEitherOrder()
    {
        var line = Line(1, "Build") with { Text = "failed to open", SourceFile = "/repo/Worker.cs" };
        var rows = LogView.Project([line], "source:\"Worker.cs\" category:Build failed to open",
            true, true, true, collapse: false);

        Assert.Single(rows);
    }

    /// <summary>The real log ring retains its newest events, counts eviction, and keeps ids across a clear.</summary>
    [Fact]
    public void LogBufferEvictsOldestEventsAndKeepsIdsAcrossClear()
    {
        LogBuffer.Clear();
        try
        {
            var logger = LogBuffer.Provider.CreateLogger("Test");
            var before = LogBuffer.ReadChanges(0);
            for (var i = 0; i < 2001; i++)
            {
                logger.LogWarning("event {Index}", i);
            }

            var changes = LogBuffer.ReadChanges(before.LastId, before.ClearVersion);
            var retained = LogBuffer.Snapshot();
            Assert.Equal(1, changes.EvictedCount);
            Assert.Equal(1, changes.DroppedTotal - before.DroppedTotal);
            Assert.Equal(2000, retained.Count);
            Assert.Equal(before.LastId + 2, retained[0].Id);
            Assert.Equal(before.LastId + 2001, retained[^1].Id);

            LogBuffer.Clear();
            var afterClear = LogBuffer.ReadChanges(changes.LastId, changes.ClearVersion);
            logger.LogWarning("after clear");

            Assert.Equal(changes.ClearVersion + 1, afterClear.ClearVersion);
            Assert.Equal(before.LastId + 2002, Assert.Single(LogBuffer.Snapshot()).Id);
        }
        finally
        {
            LogBuffer.Clear();
        }
    }

    static LogLine Line(long id, string category = "Game") => new(LogLevel.Warning,
        new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero), "same")
    {
        Id = id,
        Category = category,
    };
}
