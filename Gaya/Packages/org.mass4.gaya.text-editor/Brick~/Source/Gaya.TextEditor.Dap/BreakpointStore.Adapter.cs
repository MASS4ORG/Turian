namespace Gaya.TextEditor.Dap;

public sealed partial class BreakpointStore
{
    /// <summary>Records the adapter's answer to <c>setBreakpoints</c>: <paramref name="sent"/> are the breakpoints of the
    /// file as the request listed them, and <paramref name="results"/> the adapter's answer to each in the same order.
    /// Breakpoints that are off lose what an earlier answer said about them.</summary>
    public void ApplyAdapterResults(string path, IReadOnlyList<SourceBreakpoint> sent, IReadOnlyList<DapBreakpoint> results)
    {
        var key = Normalize(path);
        string? canonical = null;
        lock (gate)
        {
            if (byPath.TryGetValue(key, out var list) && list.Count > 0)
            {
                canonical = list[0].Path;
                for (var i = 0; i < list.Count; i++)
                {
                    var answered = IndexOfId(sent, list[i].Id);
                    if (answered >= 0 && answered < results.Count)
                    {
                        list[i] = WithResult(list[i], results[answered]);
                    }
                    else if (!list[i].Enabled)
                    {
                        list[i] = list[i].WithoutAdapterState();
                    }
                }
            }
        }
        if (canonical is not null)
        {
            Raise(BreakpointChangeKind.Verification, canonical);
        }
    }

    /// <summary>Records a <c>breakpoint</c> event: the adapter verified, moved or dropped a breakpoint it knows by id.</summary>
    public void ApplyAdapterEvent(DapBreakpointEvent change)
    {
        if (change.Breakpoint.Id is not { } adapterId)
        {
            return;
        }
        string? path = null;
        lock (gate)
        {
            foreach (var list in byPath.Values)
            {
                var index = list.FindIndex(b => b.AdapterId == adapterId);
                if (index >= 0)
                {
                    list[index] = change.Reason == "removed"
                        ? list[index].WithoutAdapterState()
                        : WithResult(list[index], change.Breakpoint);
                    path = list[index].Path;
                    break;
                }
            }
        }
        if (path is not null)
        {
            Raise(BreakpointChangeKind.Verification, path);
        }
    }

    /// <summary>Forgets everything an adapter said, as when its session ends.</summary>
    public void ResetVerification()
    {
        string[] paths;
        lock (gate)
        {
            var touched = new List<string>();
            foreach (var list in byPath.Values)
            {
                var changed = false;
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i] != list[i].WithoutAdapterState())
                    {
                        list[i] = list[i].WithoutAdapterState();
                        changed = true;
                    }
                }
                if (changed)
                {
                    touched.Add(list[0].Path);
                }
            }
            paths = [.. touched];
        }
        Raise(BreakpointChangeKind.Verification, paths);
    }

    static int IndexOfId(IReadOnlyList<SourceBreakpoint> sent, int id)
    {
        for (var i = 0; i < sent.Count; i++)
        {
            if (sent[i].Id == id)
            {
                return i;
            }
        }
        return -1;
    }

    static SourceBreakpoint WithResult(SourceBreakpoint breakpoint, DapBreakpoint result) =>
        breakpoint with
        {
            Verified = result.Verified,
            AdapterId = result.Id,
            ActualLine = result.Line is { } line && line != breakpoint.Line ? line : null,
            Message = result.Message,
        };
}
