using System.Text.Json;
using System.Text.Json.Nodes;
using Turian.Editor.Core.Play;

namespace Gaya.Plugin.Turian;

// What the mirror of the running scene asks the child.
public sealed partial class StudioPlayProcessSession
{
    TaskCompletionSource<byte[]?>? runtimeReply;
    TaskCompletionSource<byte[]?>? poseReply;
    bool oversizedPatchLogged;

    /// <summary>Sends the edits made to the running scene and asks the child for that scene.</summary>
    /// <param name="patch">The edits, or null when there are none.</param>
    /// <param name="selected">The nodes whose live values the Inspector shows.</param>
    /// <returns>
    /// A line of live values and then the serialized scene (<c>null</c> when it cannot be sent), or null when the child
    /// does not answer.
    /// </returns>
    public Task<byte[]?> SyncRuntimeAsync(JsonObject? patch, IReadOnlyList<Guid>? selected = null)
    {
        // The margin covers the rest of the control message.
        if (patch is not null && JsonSerializer.SerializeToUtf8Bytes(patch).Length >
            PlayWorkerProtocol.MaximumControlLength - 4096)
        {
            if (!oversizedPatchLogged)
            {
                studio.LogWarning("An edit is too large to send to the running game; it is not applied there");
                oversizedPatchLogged = true;
            }

            patch = null;
        }

        var reply = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref runtimeReply, reply)?.TrySetResult(null);
        if (!IsActive)
        {
            reply.TrySetResult(null);
        }

        _ = SendAsync("sync", patch: patch, selected: selected);
        return reply.Task;
    }

    /// <summary>Asks the child for the nodes that moved since its last answer to this question.</summary>
    /// <returns><see cref="PoseStream"/> records, empty when nothing moved, or null when the child does not answer.</returns>
    public Task<byte[]?> RequestPosesAsync()
    {
        var reply = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref poseReply, reply)?.TrySetResult(null);
        if (!IsActive)
        {
            reply.TrySetResult(null);
        }

        _ = SendAsync("pose");
        return reply.Task;
    }
}
