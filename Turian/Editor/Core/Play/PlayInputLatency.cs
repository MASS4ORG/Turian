namespace Turian.Editor.Core.Play;

/// <summary>
/// Measures how long each input message takes from send until the first drawn frame that reflects it. Keeps a
/// bounded set of samples, so the percentile describes recent play rather than the whole session.
/// </summary>
public sealed class PlayInputLatency
{
    /// <summary>The most samples and pending sends kept at once.</summary>
    public const int Capacity = 1000;

    readonly object gate = new();
    readonly TimeProvider timeProvider;
    readonly Queue<(long Sequence, long Timestamp)> pending = new();
    readonly double[] samples = new double[Capacity];
    int sampleCount;
    int nextSample;

    /// <summary>Creates a latency tracker using system timestamps.</summary>
    public PlayInputLatency() : this(TimeProvider.System) { }

    /// <summary>Creates a latency tracker that measures elapsed time with the supplied clock.</summary>
    /// <param name="timeProvider">The clock used for send and draw timestamps.</param>
    public PlayInputLatency(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        this.timeProvider = timeProvider;
    }

    /// <summary>Gets the number of latency samples currently kept.</summary>
    public int Count
    {
        get
        {
            lock (gate)
            {
                return sampleCount;
            }
        }
    }

    /// <summary>Remembers when an input message with <paramref name="sequence"/> was sent.</summary>
    /// <param name="sequence">The control sequence of the input message.</param>
    /// <param name="timestamp">A timestamp from this instance's <see cref="TimeProvider"/>.</param>
    public void Sent(long sequence, long timestamp)
    {
        lock (gate)
        {
            if (pending.Count == Capacity)
            {
                pending.Dequeue();
            }
            pending.Enqueue((sequence, timestamp));
        }
    }

    /// <summary>Records latency for every pending input the drawn frame reflects.</summary>
    /// <param name="appliedSequence">The last input control sequence the frame was rendered with.</param>
    public void Drawn(long appliedSequence)
    {
        lock (gate)
        {
            while (pending.Count > 0 && pending.Peek().Sequence <= appliedSequence)
            {
                var (_, timestamp) = pending.Dequeue();
                samples[nextSample] = timeProvider.GetElapsedTime(timestamp).TotalMilliseconds;
                nextSample = (nextSample + 1) % Capacity;
                sampleCount = Math.Min(sampleCount + 1, Capacity);
            }
        }
    }

    /// <summary>The nearest-rank 95th percentile of the kept samples, in milliseconds; zero when there are none.</summary>
    public double P95Milliseconds()
    {
        lock (gate)
        {
            if (sampleCount == 0)
            {
                return 0;
            }
            var sorted = samples.AsSpan(0, sampleCount).ToArray();
            Array.Sort(sorted);
            var rank = (int)Math.Ceiling(0.95 * sorted.Length) - 1;
            return sorted[rank];
        }
    }

    /// <summary>Forgets all pending sends and samples, for a new session.</summary>
    public void Reset()
    {
        lock (gate)
        {
            pending.Clear();
            sampleCount = 0;
            nextSample = 0;
        }
    }
}
