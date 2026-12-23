namespace Turian.Editor.Core;

/// <summary>
/// The project's <see cref="UndoService"/> as the history of a scene or asset tab, so those documents keep the one
/// chronological stack they share.
/// </summary>
/// <param name="service">Resolves the undo service when the history is used; null leaves the history empty.</param>
/// <param name="document">The asset id steps recorded here belong to; the current document when null.</param>
public sealed class UndoServiceHistory(Func<UndoService?> service, Guid? document = null) : IDocumentHistory
{
    // The label of the outermost open group, which names the step its changes make.
    string? group;

    /// <inheritdoc />
    public Guid? LatestStepId
    {
        get
        {
            var undo = service();
            undo?.Flush();
            return undo?.History.UndoSteps.LastOrDefault() is { Sealed: false } step
                   && step.Document == document ? step.Id : null;
        }
    }

    /// <inheritdoc />
    public void Seal()
    {
        if (document is { } id && service() is { } undo)
        {
            undo.Flush();
            undo.History.Seal(id);
        }
    }

    /// <inheritdoc />
    public bool CanUndo => service()?.CanUndo ?? false;

    /// <inheritdoc />
    public bool CanRedo => service()?.CanRedo ?? false;

    /// <inheritdoc />
    public string? UndoLabel => service()?.UndoLabel;

    /// <inheritdoc />
    public string? RedoLabel => service()?.RedoLabel;

    /// <inheritdoc />
    public void Record(string label, Action undo, Action redo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(undo);
        ArgumentNullException.ThrowIfNull(redo);

        var history = service();
        if (history is null || history.IsRestoring)
        {
            return;
        }

        // The service performs a step as it records it, and this change is already made.
        var made = false;
        history.PerformContributed(group ?? label, () =>
        {
            if (made)
            {
                redo();
            }

            made = true;
        }, undo, document);
    }

    /// <inheritdoc />
    public IDisposable BeginGroup(string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        var undo = service();
        undo?.BeginGesture();
        var outermost = group is null;
        group ??= label;
        return new ContributionLifetime(() =>
        {
            if (outermost)
            {
                group = null;
            }

            undo?.EndGesture();
        });
    }

    /// <inheritdoc />
    public void Undo() => Step(static undo => undo.Undo());

    /// <inheritdoc />
    public void Redo() => Step(static undo => undo.Redo());

    // A step that reaches for another document's history while it is replayed must not start on the next one.
    void Step(Action<UndoService> step)
    {
        if (service() is { IsRestoring: false } undo)
        {
            step(undo);
        }
    }

    /// <summary>Forgets the document's steps; the project-wide history is left alone.</summary>
    public void Clear()
    {
        if (document is { } id)
        {
            service()?.History.Remove(id);
        }
    }
}
