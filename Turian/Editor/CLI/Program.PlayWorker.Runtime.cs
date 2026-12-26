using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using Turian.Editor.Core.Play;

namespace Turian.Editor.CLI;

// The worker's side of Studio's mirror of the running scene.
public static partial class Program
{
    static void ApplyRuntimePatch(PlayModeService play, JsonObject patch)
    {
        try
        {
            var live = play.PlayRoot!;
            var scene = SceneMirror.Apply(Serializer.Serialize(live), patch, out var touched);
            var incoming = Serializer.LoadData<Node>(scene, play.Services!.GetService<IAssetLoader>())
                ?? throw new InvalidDataException("The patched scene is empty.");
            foreach (var added in SceneMirror.Sync(live, incoming, touched).Added)
            {
                (added as Node)?.Start();
                (added as Component)?.EnsureStarted();
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log.Logger.LogWarning(error, "An edit to the running scene failed; game continues.");
        }
    }

    // One line of the selected objects' live values, then the scene: Studio skips loading a scene that did not change.
    // "null" answers a scene that cannot be sent, so Studio's request never stays open.
    static byte[] CaptureRuntime(PlayModeService play, Guid[]? selected, ref bool warned)
    {
        try
        {
            var values = play.PlayRoot is { } root && selected is { Length: > 0 }
                ? LiveValues.Read(root, selected)
                : [];
            byte[] payload =
                [.. Encoding.UTF8.GetBytes(values.ToJsonString()), (byte)'\n', .. SceneMirror.Snapshot(play.PlayRoot!)];
            if (payload.Length <= PlayWorkerProtocol.MaximumFrameLength)
            {
                return payload;
            }

            throw new InvalidDataException($"The running scene takes {payload.Length} bytes, too large to show.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (!warned)
            {
                Log.Logger.LogWarning(error, "The Scene Tree cannot show the running scene; game continues.");
                warned = true;
            }

            return "{}\nnull"u8.ToArray();
        }
    }

    static void WriteWorkerPoses(Stream pipe, ReadOnlyMemory<byte> records, Guid session, long generation,
        long revision, long[] outputSequence, SemaphoreSlim outputLock, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        outputLock.Wait(timeout.Token);
        try
        {
            PlayWorkerProtocol.WritePosesAsync(pipe, session, generation, revision,
                Interlocked.Increment(ref outputSequence[0]), records, timeout.Token).GetAwaiter().GetResult();
        }
        finally { outputLock.Release(); }
    }

    static void WriteWorkerRuntime(Stream pipe, byte[] payload, Guid session, long generation, long revision,
        long[] outputSequence, SemaphoreSlim outputLock, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        outputLock.Wait(timeout.Token);
        try
        {
            PlayWorkerProtocol.WriteRuntimeAsync(pipe, session, generation, revision,
                Interlocked.Increment(ref outputSequence[0]), payload,
                timeout.Token).GetAwaiter().GetResult();
        }
        finally { outputLock.Release(); }
    }
}
