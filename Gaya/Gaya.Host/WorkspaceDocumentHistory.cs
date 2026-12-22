namespace Gaya.Host;

/// <summary>
/// The undo and redo steps of one document opened through <see cref="WorkspaceDocuments"/>. A new change drops the
/// steps that were undone, and only the newest <see cref="Capacity"/> steps are kept.
/// </summary>
public sealed class WorkspaceDocumentHistory : IDocumentHistory
{
    /// <summary>How many steps are kept.</summary>
    public const int Capacity = 500;

    sealed record Step(string Label, Action Undo, Action Redo);

    readonly List<Step> done = [];
    readonly List<Step> undone = [];
    readonly List<Step> group = [];
    string groupLabel = string.Empty;
    int depth;

    /// <inheritdoc />
    public bool CanUndo => done.Count > 0;

    /// <inheritdoc />
    public bool CanRedo => undone.Count > 0;

    /// <inheritdoc />
    public string? UndoLabel => done.Count > 0 ? done[^1].Label : null;

    /// <inheritdoc />
    public string? RedoLabel => undone.Count > 0 ? undone[^1].Label : null;

    /// <inheritdoc />
    public void Record(string label, Action undo, Action redo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(redo);

        var step = new Step(label, undo, redo);
        if (depth > 0)
        {
            group.Add(step);
            return;
        }

        Push(step);
    }

    /// <inheritdoc />
    public IDisposable BeginGroup(string label)
    {
        if (depth++ == 0)
        {
            groupLabel = label;
        }

        return new GroupScope(this);
    }

    /// <inheritdoc />
    public void Undo()
    {
        if (done.Count == 0)
        {
            return;
        }

        var step = done[^1];
        done.RemoveAt(done.Count - 1);
        undone.Add(step);
        step.Undo();
    }

    /// <inheritdoc />
    public void Redo()
    {
        if (undone.Count == 0)
        {
            return;
        }

        var step = undone[^1];
        undone.RemoveAt(undone.Count - 1);
        done.Add(step);
        step.Redo();
    }

    /// <inheritdoc />
    public void Clear()
    {
        done.Clear();
        undone.Clear();
        group.Clear();
    }

    void Push(Step step)
    {
        undone.Clear();
        done.Add(step);
        if (done.Count > Capacity)
        {
            done.RemoveAt(0);
        }
    }

    void EndGroup()
    {
        if (--depth > 0 || group.Count == 0)
        {
            return;
        }

        var steps = group.ToArray();
        group.Clear();
        Push(new Step(groupLabel,
            () =>
            {
                for (var index = steps.Length - 1; index >= 0; index--)
                {
                    steps[index].Undo();
                }
            },
            () =>
            {
                foreach (var step in steps)
                {
                    step.Redo();
                }
            }));
    }

    sealed class GroupScope(WorkspaceDocumentHistory owner) : IDisposable
    {
        bool ended;

        public void Dispose()
        {
            if (ended)
            {
                return;
            }

            ended = true;
            owner.EndGroup();
        }
    }
}
