namespace Gaya.Plugin.Turian;

/// <summary>
/// Translates what background tasks say about themselves where Studio draws it. Core keeps the English words, so a
/// task's label, note and status are looked up here by their authored text and unknown text passes through.
/// </summary>
static class TaskText
{
    /// <summary>The label of a task or phase in the Studio language.</summary>
    /// <param name="text">The localization to translate with.</param>
    /// <param name="task">The task or phase.</param>
    /// <returns>The translated label.</returns>
    public static string Label(StudioLocalization text, BackgroundTask task) => text.T(task.Label);

    /// <summary>The status word of a task in the Studio language.</summary>
    /// <param name="text">The localization to translate with.</param>
    /// <param name="status">The status to name.</param>
    /// <returns>The translated word.</returns>
    public static string Status(StudioLocalization text, BackgroundTaskStatus status) => text.T(status.Text());

    /// <summary>A phase with its item counter, such as "Importing (3/10)", or just its label.</summary>
    /// <param name="text">The localization to translate with.</param>
    /// <param name="phase">The phase to name.</param>
    /// <returns>The translated line.</returns>
    public static string Phase(StudioLocalization text, BackgroundTask phase) => phase.UnitsTotal > 0
        ? text.T("{0} ({1}/{2})", Label(text, phase), phase.UnitsDone, phase.UnitsTotal)
        : Label(text, phase);

    /// <summary>A task with its note, as one line: "label: note", or just the label.</summary>
    /// <param name="text">The localization to translate with.</param>
    /// <param name="task">The task or phase.</param>
    /// <returns>The translated line.</returns>
    public static string WithNote(StudioLocalization text, BackgroundTask task) => task.Note.Length > 0
        ? text.T("{0}: {1}", Label(text, task), text.T(task.Note))
        : Label(text, task);

    /// <summary>The one line that summarises a root task and its active phase, as the status bar shows it.</summary>
    /// <param name="text">The localization to translate with.</param>
    /// <param name="task">The root to describe.</param>
    /// <param name="rollup">Its aggregate.</param>
    /// <returns>The translated line.</returns>
    public static string Describe(StudioLocalization text, BackgroundTask task, TaskRollup rollup)
    {
        if (rollup.ActiveChild is { } child)
        {
            return child.UnitsTotal > 0
                ? text.T("{0} — {1} ({2}/{3})", Label(text, task), Label(text, child), child.UnitsDone,
                    child.UnitsTotal)
                : text.T("{0} — {1}", Label(text, task), Label(text, child));
        }

        return task.UnitsTotal > 0 ? Phase(text, task) : WithNote(text, task);
    }
}
