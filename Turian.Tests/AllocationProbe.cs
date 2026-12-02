namespace Turian.Tests;

/// <summary>
/// Measures the bytes a workload allocates on the calling thread, immune to one-off runtime or instrumentation events.
/// A steady-state allocation shows in every measured window; a tier-up, lazy runtime initialisation or coverage probe
/// first-use shows in only one, so the minimum over several windows is the workload's own cost.
/// </summary>
static class AllocationProbe
{
    /// <summary>Runs <paramref name="workload"/> in several windows and returns the fewest bytes any one allocated.</summary>
    public static long Minimum(Action workload, int windows = 5)
    {
        var least = long.MaxValue;
        for (var window = 0; window < windows; window++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            workload();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return least;
    }
}
