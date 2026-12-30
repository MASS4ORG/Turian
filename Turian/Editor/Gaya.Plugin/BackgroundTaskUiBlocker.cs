namespace Gaya.Plugin.Turian;

sealed class BackgroundTaskUiBlocker(BackgroundTaskManager tasks, StudioLocalization? localization = null) : IUiBlocker
{
    readonly StudioLocalization text = localization ?? new StudioLocalization();

    /// <inheritdoc />
    public bool IsBlocked => tasks.IsUiBlocked;

    /// <inheritdoc />
    public string Message => tasks.BlockingTask is { } task ? TaskText.Label(text, task) : text.T("Working…");

    /// <inheritdoc />
    public UiBlockerProgress? Progress
    {
        get
        {
            var snapshot = tasks.Snapshot();
            var root = snapshot.FirstOrDefault(task => task is { IsActive: true, BlocksUi: true });
            if (root is null)
            {
                return null;
            }

            var phase = ActivePhase(snapshot, root);
            return new UiBlockerProgress(TaskText.Label(text, root), Detail(root, phase), Fraction(phase), Counter(phase),
                root.Elapsed(DateTimeOffset.UtcNow),
                root is { Cancellable: true, CancelRequested: false } ? () => tasks.RequestCancel(root.Id) : null);
        }
    }

    string Detail(BackgroundTask root, BackgroundTask phase)
    {
        if (root.CancelRequested)
        {
            return text.T("Cancelling…");
        }

        if (phase.Id == root.Id)
        {
            return text.T(phase.Note);
        }

        return TaskText.WithNote(text, phase);
    }

    static float? Fraction(BackgroundTask phase) =>
        phase.UnitsTotal > 0 || phase.Progress > 0 ? phase.Fraction : null;

    static string Counter(BackgroundTask phase) =>
        phase.UnitsTotal > 0 ? $"{phase.UnitsDone:N0} / {phase.UnitsTotal:N0}" : "";

    static BackgroundTask ActivePhase(IReadOnlyList<BackgroundTask> tasks, BackgroundTask parent)
    {
        while (tasks.FirstOrDefault(task => task.ParentId == parent.Id && task.IsActive) is { } child)
        {
            parent = child;
        }

        return parent;
    }
}
