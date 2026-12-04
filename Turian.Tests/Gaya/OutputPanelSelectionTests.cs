namespace Turian.Tests;

/// <summary>Tests for which log row a selection move lands on in the output panel.</summary>
public class OutputPanelSelectionTests
{
    static int TargetRow(int selected, int delta, int count) =>
        (int)typeof(global::Gaya.Plugin.Turian.OutputPanel)
            .GetMethod("TargetRow", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [selected, delta, count])!;

    /// <summary>A step moves from the selection, starting at the first row when nothing is selected, and clamps to the list.</summary>
    [Theory]
    [InlineData(-1, 1, 5, 0)]
    [InlineData(-1, -1, 5, 0)]
    [InlineData(2, 1, 5, 3)]
    [InlineData(3, -1, 5, 2)]
    [InlineData(3, 10, 5, 4)]
    [InlineData(0, -10, 5, 0)]
    public void TargetRow_StepsFromTheSelectionAndClamps(int selected, int delta, int count, int expected) =>
        Assert.Equal(expected, TargetRow(selected, delta, count));

    /// <summary>The sentinel deltas jump to the first row or the last row.</summary>
    [Fact]
    public void TargetRow_SentinelDeltasJumpToTheEnds()
    {
        Assert.Equal(0, TargetRow(3, int.MinValue, 5));
        Assert.Equal(4, TargetRow(1, int.MaxValue, 5));
    }
}
