using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>
/// Applies workspace edits, which a rename, a code action or a server's own request produces. The whole edit is
/// validated first (versions of open documents, ranges inside the text, files readable and writable); only then are
/// the files written and the open documents edited, so a refused edit changes nothing. An open document changes as one
/// undo step; any other file is read, edited in memory and replaced atomically with its encoding, byte order mark and
/// line breaks kept. Requests wait for <see cref="Update"/>, which the host calls on the UI thread each frame, because
/// the editors may only be touched there.
/// </summary>
/// <param name="documents">The open documents, which are edited in place.</param>
/// <param name="logger">Where refused edits and failed writes are reported, or null for none.</param>
public sealed class WorkspaceEditApplier(OpenTextDocuments documents, ILogger? logger = null)
    : IWorkspaceEditApplier
{
    readonly ConcurrentQueue<Pending> queue = new();
    readonly ILogger log = logger ?? NullLogger.Instance;

    sealed record Pending(
        WorkspaceEditRequest Request, CancellationToken Cancellation, TaskCompletionSource<WorkspaceEditResult> Done);

    /// <inheritdoc />
    public Task<WorkspaceEditResult> ApplyAsync(WorkspaceEditRequest request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var done = new TaskCompletionSource<WorkspaceEditResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Enqueue(new Pending(request, cancellation, done));
        return done.Task;
    }

    /// <summary>Runs the edits requested since the last call; call it on the UI thread every frame.</summary>
    public void Update()
    {
        while (queue.TryDequeue(out var item))
        {
            if (item.Cancellation.IsCancellationRequested)
            {
                item.Done.TrySetCanceled(item.Cancellation);
                continue;
            }

            try
            {
                item.Done.TrySetResult(Apply(item.Request));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                log.LogError(error, "Applying the edit '{Label}' failed", item.Request.Label);
                item.Done.TrySetResult(WorkspaceEditResult.Failed(error.Message));
            }
        }
    }

    /// <summary>Applies the changes at once. Only the UI thread may call it.</summary>
    /// <param name="request">The changes.</param>
    /// <returns>Whether the edit was applied; when it was not, nothing was changed.</returns>
    public WorkspaceEditResult Apply(WorkspaceEditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = new EditPlan(documents);
        for (var index = 0; index < request.Changes.Count; index++)
        {
            if (plan.Add(request.Changes[index]) is { } reason)
            {
                return Refuse(request, reason, index);
            }
        }

        if (plan.Seal() is { } sealedReason)
        {
            return Refuse(request, sealedReason, null);
        }

        if (WriteFiles(plan) is { } writeFailure)
        {
            return Refuse(request, writeFailure, null);
        }

        foreach (var open in plan.Files.Where(static file => file is { Open: not null, Edits.Count: > 0 }))
        {
            open.Open!.State.ApplyEdits(open.Edits, request.Label);
        }

        var written = plan.Files.Where(static file => file is { Open: null, Changes: true })
            .Select(static file => new WrittenFile(file.Path, file.Created)).ToList();
        return new WorkspaceEditResult(
            true, FilesChanged: plan.Files.Count(static file => file.Changes), WrittenFiles: written);
    }

    WorkspaceEditResult Refuse(WorkspaceEditRequest request, string reason, int? change)
    {
        log.LogWarning("The edit '{Label}' was not applied: {Reason}", request.Label, reason);
        return WorkspaceEditResult.Failed(reason, change);
    }

    // Writes every closed file as a unit: all content is staged first, and a failure while moving it into place puts
    // back what was already replaced.
    string? WriteFiles(EditPlan plan)
    {
        var writes = plan.Files.Where(static file => file is { Open: null, Changes: true }).ToList();
        var staged = new List<(EditPlan.FilePlan File, string Temporary)>();
        try
        {
            foreach (var file in writes)
            {
                if (file.Created)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
                }

                staged.Add((file, AtomicFile.Stage(file.Path, file.NewBytes!)));
            }

            if (plan.ChangedSinceRead(writes) is { } changed)
            {
                return changed;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            staged.ForEach(static item => AtomicFile.Discard(item.Temporary));
            return $"A file could not be written: {error.Message}";
        }

        return Commit(staged);
    }

    string? Commit(List<(EditPlan.FilePlan File, string Temporary)> staged)
    {
        var done = new List<EditPlan.FilePlan>();
        foreach (var (file, temporary) in staged)
        {
            try
            {
                AtomicFile.Commit(temporary, file.Path, overwrite: !file.Created);
                done.Add(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                staged.Where(item => !done.Contains(item.File)).ToList()
                    .ForEach(static item => AtomicFile.Discard(item.Temporary));
                Restore(done);
                return $"{Path.GetFileName(file.Path)} could not be written: {error.Message}";
            }
        }

        return null;
    }

    void Restore(List<EditPlan.FilePlan> done)
    {
        foreach (var file in done)
        {
            try
            {
                if (file.Created)
                {
                    File.Delete(file.Path);
                }
                else
                {
                    AtomicFile.Write(file.Path, file.OriginalBytes!);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                log.LogError(error, "{Path} could not be restored after a failed edit", file.Path);
            }
        }
    }
}
