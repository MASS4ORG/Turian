using System.Diagnostics;
using System.Security.Cryptography;

namespace Gaya.TextEditor;

public sealed partial class TextWorkspaceDocument
{
    const string ChangedOnDisk = "The file changed on disk.";
    const string DeletedOnDisk = "The file was deleted.";

    /// <summary>What a look at a file tells about whether it changed.</summary>
    readonly record struct FileStamp(long Length, DateTime LastWriteUtc);

    Encoding encoding = Encoding.UTF8;
    bool hasBom;
    string? encodingReadOnlyReason;
    string savedText = string.Empty;
    int savedVersion;
    int checkedVersion = -1;
    bool differs;
    FileStamp stamp;
    byte[] hash = [];
    bool missing;
    string? conflict;
    long lastCheck = Stopwatch.GetTimestamp();

    /// <inheritdoc />
    public string? Conflict => conflict;

    /// <inheritdoc />
    public DocumentSaveResult Save(bool overwrite = false)
    {
        if (IsReadOnly)
        {
            return DocumentSaveResult.Failed(ReadOnlyReason ?? "The document is read-only.");
        }

        if (conflict is not null && !overwrite)
        {
            return DocumentSaveResult.Failed(conflict);
        }

        if (conflict is null && !Differs())
        {
            return DocumentSaveResult.Saved;
        }

        byte[] bytes;
        try
        {
            bytes = TextFile.Encode(State.Document.ToFileText(), encoding, hasBom);
            WriteAtomically(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or EncoderFallbackException)
        {
            return DocumentSaveResult.Failed(exception.Message);
        }

        stamp = StampOf(SourcePath);
        hash = SHA256.HashData(bytes);
        savedText = State.Document.Buffer.Text;
        savedVersion = State.Document.Version;
        savedFormat = Format;
        checkedVersion = -1;
        missing = false;
        conflict = null;
        notice = null;
        history.Seal();
        State.Document.BreakUndoGroup();
        rememberedStepId = null;
        Publish();
        RaiseSaved();
        return DocumentSaveResult.Saved;
    }

    /// <inheritdoc />
    public void Reload()
    {
        try
        {
            var (bytes, fileStamp) = ReadSource();
            ApplyContent(bytes, fileStamp);
            notice = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            missing = exception is FileNotFoundException or DirectoryNotFoundException;
            conflict = missing ? DeletedOnDisk : $"The file could not be read: {exception.Message}";
        }

        Publish();
    }

    /// <summary>
    /// Looks at the file, at most once per <see cref="ExternalCheckInterval"/>, for changes made elsewhere: a clean
    /// document reloads silently with a notice, an edited one reports a conflict.
    /// </summary>
    public void CheckSource()
    {
        if (IsDisposed || Stopwatch.GetElapsedTime(lastCheck) < ExternalCheckInterval)
        {
            return;
        }

        lastCheck = Stopwatch.GetTimestamp();
        if (!File.Exists(SourcePath))
        {
            MarkMissing();
            return;
        }

        if (!missing && StampOf(SourcePath) == stamp)
        {
            return;
        }

        try
        {
            var (bytes, fileStamp) = ReadSource();
            Adopt(bytes, fileStamp);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file that another program is still writing is looked at again at the next check.
        }
    }

    // Takes in what a look at the changed file found: nothing new, a reload or a conflict.
    void Adopt(byte[] bytes, FileStamp fileStamp)
    {
        var wasMissing = missing;
        var current = SHA256.HashData(bytes);
        stamp = fileStamp;
        if (current.AsSpan().SequenceEqual(hash))
        {
            if (wasMissing)
            {
                missing = false;
                conflict = null;
                Publish();
            }

            return;
        }

        hash = current;
        if (Differs())
        {
            missing = false;
            conflict = ChangedOnDisk;
        }
        else
        {
            ApplyContent(bytes, fileStamp);
            notice = "The file changed on disk and was reloaded.";
        }

        Publish();
    }

    void MarkMissing()
    {
        if (missing)
        {
            return;
        }

        missing = true;
        conflict = DeletedOnDisk;
        Publish();
    }

    // Whether the editor's text differs from what the file held when it was read or written last.
    bool TextDiffers()
    {
        var document = State.Document;
        if (document.Version == savedVersion)
        {
            return false;
        }

        if (checkedVersion != document.Version)
        {
            checkedVersion = document.Version;
            differs = document.Buffer.Length != savedText.Length
                      || !string.Equals(document.Buffer.Text, savedText, StringComparison.Ordinal);
        }

        return differs;
    }

    // Replaces the text with the file's, which drops the edits, the undo steps and any conflict.
    void ApplyContent(byte[] bytes, FileStamp fileStamp)
    {
        var content = TextFile.Decode(bytes);
        (encoding, hasBom) = bytes.Length > 0
            ? (content.Encoding, content.HasBom)
            : (NewFormat.Encoding, NewFormat.HasBom);
        encodingReadOnlyReason = content.ReadOnlyReason;
        stamp = fileStamp;
        hash = SHA256.HashData(bytes);
        savedText = TextBufferText.NormalizeLineBreaks(content.Text);
        missing = false;
        conflict = null;
        history.Clear();
        rememberedStepId = null;
        State.Text = content.Text;
        AdoptFormat();
        savedVersion = State.Document.Version;
        checkedVersion = -1;
        lastUndoCount = 0;
        ApplyReadOnly();
    }

    // The stamp comes first: a change between the two reads shows at the next check.
    (byte[] Bytes, FileStamp Stamp) ReadSource()
    {
        var fileStamp = StampOf(SourcePath);
        using var stream = new FileStream(SourcePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return (bytes, fileStamp);
    }

    static FileStamp StampOf(string path)
    {
        var info = new FileInfo(path);
        return new FileStamp(info.Length, info.LastWriteTimeUtc);
    }

    // The file is replaced in one step, so a failed write never leaves half of the text behind.
    void WriteAtomically(byte[] bytes) => AtomicFile.Write(SourcePath, bytes);

    void RaiseSaved()
    {
        foreach (var handler in Saved?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action)handler)();
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "A listener of {Path} failed after it was saved", SourcePath);
            }
        }
    }
}
