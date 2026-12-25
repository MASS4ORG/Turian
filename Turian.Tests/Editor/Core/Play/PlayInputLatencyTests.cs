using Turian.Editor.Core.Play;

namespace Turian.Tests.Editor.Core.Play;

/// <summary>Checks the input-to-drawn-frame latency samples kept for a Play session.</summary>
public sealed class PlayInputLatencyTests
{
    /// <summary>Only inputs at or before the drawn frame's applied sequence produce a sample, and only once.</summary>
    [Fact]
    public void RecordsEachInputOnceWhenAFrameReflectsIt()
    {
        var latency = new PlayInputLatency();
        var sent = Stopwatch.GetTimestamp() - Stopwatch.Frequency / 20;
        latency.Sent(1, sent);
        latency.Sent(2, sent);
        latency.Sent(3, sent);

        latency.Drawn(2);
        Assert.Equal(2, latency.Count);
        latency.Drawn(2);
        Assert.Equal(2, latency.Count);
        latency.Drawn(3);
        Assert.Equal(3, latency.Count);
        Assert.True(latency.P95Milliseconds() >= 50);
    }

    /// <summary>The percentile is the nearest-rank value, so 20 samples of 1..20 ms report the 19 ms one.</summary>
    [Fact]
    public void P95UsesTheNearestRankSample()
    {
        var timeProvider = new TestTimeProvider();
        var latency = new PlayInputLatency(timeProvider);
        const long drawTimestamp = 20;
        for (var sequence = 1; sequence <= 20; sequence++)
        {
            latency.Sent(sequence, drawTimestamp - sequence);
        }

        timeProvider.Advance(drawTimestamp);
        latency.Drawn(20);

        Assert.Equal(20, latency.Count);
        Assert.Equal(19, latency.P95Milliseconds());
    }

    sealed class TestTimeProvider : TimeProvider
    {
        public long Timestamp { get; private set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Timestamp;
        public void Advance(long milliseconds) => Timestamp += milliseconds;
    }

    /// <summary>Both the pending sends and the samples stay bounded, keeping the newest entries.</summary>
    [Fact]
    public void StaysBoundedAndResets()
    {
        var latency = new PlayInputLatency();
        var now = Stopwatch.GetTimestamp();
        for (var sequence = 1; sequence <= PlayInputLatency.Capacity + 500; sequence++)
        {
            latency.Sent(sequence, now);
        }

        latency.Drawn(PlayInputLatency.Capacity + 500);
        Assert.Equal(PlayInputLatency.Capacity, latency.Count);

        latency.Reset();
        Assert.Equal(0, latency.Count);
        Assert.Equal(0, latency.P95Milliseconds());
    }
}
