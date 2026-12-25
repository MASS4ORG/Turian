namespace Gaya.TextEditor.Tests;

/// <summary>An undo history with real steps, in which tests can also record steps of other documents.</summary>
public sealed class FakeHistory : IDocumentHistory
{
    sealed class Step(string label, Action undo, Action redo, bool own)
    {
        public Guid Id { get; } = Guid.NewGuid();

        public string Label => label;

        public bool Own => own;

        public bool Sealed { get; set; }

        public Action Undo => undo;

        public Action Redo => redo;
    }

    readonly List<Step> done = [];
    readonly List<Step> undone = [];
    bool replaying;

    public int Steps => done.Count;

    public int ClearCount { get; private set; }

    public int SealCount { get; private set; }

    public Guid? LatestStepId => done.Count > 0 && done[^1] is { Own: true, Sealed: false } step ? step.Id : null;

    public bool CanUndo => done.Count > 0;

    public bool CanRedo => undone.Count > 0;

    public string? UndoLabel => CanUndo ? done[^1].Label : null;

    public string? RedoLabel => CanRedo ? undone[^1].Label : null;

    public void Seal()
    {
        SealCount++;
        SealLatest();
    }

    public void Record(string label, Action undo, Action redo)
    {
        if (!replaying)
        {
            Add(new Step(label, undo, redo, own: true));
        }
    }

    /// <summary>Records a step that belongs to another document.</summary>
    public void RecordOther(string label, Action undo, Action redo) => Add(new Step(label, undo, redo, own: false));

    public int Groups { get; private set; }

    public IDisposable BeginGroup(string label)
    {
        Groups++;
        return new Group();
    }

    public void Undo() => Replay(done, undone, static step => step.Undo());

    public void Redo() => Replay(undone, done, static step => step.Redo());

    public void Clear()
    {
        ClearCount++;
        done.Clear();
        undone.Clear();
    }

    void SealLatest()
    {
        if (done.Count > 0)
        {
            done[^1].Sealed = true;
        }
    }

    void Add(Step step)
    {
        undone.Clear();
        SealLatest();
        done.Add(step);
    }

    void Replay(List<Step> from, List<Step> to, Action<Step> effect)
    {
        if (from.Count == 0)
        {
            return;
        }

        var step = from[^1];
        step.Sealed = true;
        replaying = true;
        try
        {
            effect(step);
        }
        finally
        {
            replaying = false;
        }

        from.Remove(step);
        to.Add(step);
        if (from.Count > 0)
        {
            from[^1].Sealed = true;
        }
    }

    sealed class Group : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
