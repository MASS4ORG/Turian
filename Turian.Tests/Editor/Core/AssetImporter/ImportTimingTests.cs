namespace Turian.Tests;

/// <summary>Verifies the import timing switch, the per-stage counters and the table format.</summary>
[Collection(SerialTests.Name)]
public sealed class ImportTimingTests
{
    /// <summary>Only the values 1 and true, in any letter case, turn timing on.</summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("yes", false)]
    [InlineData("1", true)]
    [InlineData("TRUE", true)]
    public void SwitchAcceptsOnlyOneOrTrue(string? value, bool expected) =>
        Assert.Equal(expected, ImportTiming.IsEnabled(value));

    /// <summary>Each record adds its ticks and one call to the named stage only.</summary>
    [Fact]
    public void RecordAccumulatesTicksAndCallsPerStage()
    {
        ImportTiming.Record("test.counting", 100);
        ImportTiming.Record("test.counting", 50);

        var total = ImportTiming.Get("test.counting");
        Assert.Equal(150, total.Ticks);
        Assert.Equal(2, total.Calls);
        Assert.Equal(default, ImportTiming.Get("test.never-recorded"));
    }

    /// <summary>A probe counts one call when timing is on and nothing when it is off.</summary>
    [Fact]
    public void ProbeRecordsOnlyWhenEnabled()
    {
        var start = ImportTiming.Begin();
        ImportTiming.End("test.probe", start);

        Assert.Equal(ImportTiming.Enabled ? 1 : 0, ImportTiming.Get("test.probe").Calls);
    }

    /// <summary>The table lists each stage with its total and average milliseconds.</summary>
    [Fact]
    public void FormatTableListsTotalsAndAverages()
    {
        var text = ImportTiming.FormatTable(
            [("fbx.build", new ImportTiming.StageTotal(Stopwatch.Frequency * 2, 4))]);

        Assert.Contains("fbx.build", text, StringComparison.Ordinal);
        Assert.Contains("2000.0", text, StringComparison.Ordinal);
        Assert.Contains("500.0", text, StringComparison.Ordinal);
    }
}
