using System.ComponentModel;

namespace Gaya.Ai.Api;

sealed partial class ApiTools
{
    const long FileLimit = 10 * 1024 * 1024;
    const int WriteLimit = 1024 * 1024;
    const int ReadLimit = 100_000;
    const string Unreadable = "\0unreadable";

    static readonly UTF8Encoding Strict = new(false, true);

    Task<string> ReadFileAsync([Description("Path, relative to the working folder.")] string path,
        [Description("First line, from 1.")] int first_line = 1, [Description("How many lines.")] int lines = 2000,
        CancellationToken cancellation = default)
    {
        var real = paths.Real(path);
        return CallAsync(Call($"Read {path}", ToolKind.Read, real), Consent("Read", real, false), real, false,
            async () =>
            {
                var (text, _) = await TextAsync(real, cancellation).ConfigureAwait(false);
                var part = string.Join('\n', text.Split('\n').Skip(Math.Max(first_line, 1) - 1).Take(lines));
                return (true, part.Length <= ReadLimit ? part : part[..ReadLimit] + "\n[cut; read by lines]");
            }, cancellation);
    }

    Task<string> WriteFileAsync([Description("Path, relative to the working folder.")] string path,
        [Description("The whole new text.")] string content, CancellationToken cancellation = default)
    {
        var real = paths.Real(path);
        var old = ReadOrNull(real);
        return ChangeAsync("Write", path, real, old, content, cancellation);
    }

    Task<string> EditFileAsync([Description("Path, relative to the working folder.")] string path,
        [Description("The exact text to replace; it must occur once.")] string old_text,
        [Description("The replacement.")] string new_text, CancellationToken cancellation = default)
    {
        var real = paths.Real(path);
        var old = ReadOrNull(real);
        if (old?.Contains("\r\n", StringComparison.Ordinal) == true && !old_text.Contains('\r'))
        {
            (old_text, new_text) = (old_text.ReplaceLineEndings("\r\n"), new_text.ReplaceLineEndings("\r\n"));
        }

        var at = old is null || old_text.Length == 0 ? -1 : old.IndexOf(old_text, StringComparison.Ordinal);
        if (at < 0 || old!.IndexOf(old_text, at + 1, StringComparison.Ordinal) >= 0)
        {
            // Whether a piece is there tells about the content, so a file that needs consent to read asks first.
            return CallAsync(Call($"Edit {path}", ToolKind.Edit, real), Consent("Read", real, false), real, true,
                () => Task.FromResult((false, at < 0
                    ? "Error: old_text was not found in the file."
                    : "Error: old_text occurs more than once; include more of its surroundings.")), cancellation);
        }

        return ChangeAsync("Edit", path, real, old, string.Concat(old.AsSpan(0, at), new_text,
            old.AsSpan(at + old_text.Length)), cancellation);
    }

    Task<string> ChangeAsync(string verb, string path, string real, string? old, string next,
        CancellationToken cancellation)
    {
        var call = Call($"{verb} {path}", ToolKind.Edit, real) with { Edits = [new FileEdit(real, old, next)] };
        return CallAsync(call, Consent(verb, real, true), $"{real}\n{Diff(old, next)}", true,
            () => SaveAsync(path, real, old, next, cancellation), cancellation);
    }

    async Task<(bool Ok, string Output)> SaveAsync(string path, string real, string? old, string next,
        CancellationToken cancellation)
    {
        if (next.Length > WriteLimit)
        {
            return (false, "Error: the text is too large to write.");
        }

        // Checked again: a link may have changed while the user decided.
        if (old == Unreadable || paths.Real(path) != real || ReadOrNull(real) != old)
        {
            return (false, "Error: the file is not readable text, or it changed meanwhile.");
        }

        var mark = old is not null && HasMark(await File.ReadAllBytesAsync(real, cancellation).ConfigureAwait(false));
        Directory.CreateDirectory(Path.GetDirectoryName(real)!);
        await File.WriteAllTextAsync(real, next, new UTF8Encoding(mark), cancellation).ConfigureAwait(false);
        return (true, $"Saved {real}.");
    }

    static bool HasMark(byte[] bytes) => bytes is [0xEF, 0xBB, 0xBF, ..];

    /// <summary>The changed lines with the common start and end left out.</summary>
    static string Diff(string? old, string next)
    {
        var before = old?.Split('\n') ?? [];
        var after = next.Split('\n');
        var start = before.Zip(after).TakeWhile(static pair => pair.First == pair.Second).Count();
        var end = before.Skip(start).Reverse().Zip(after.Skip(start).Reverse())
            .TakeWhile(static pair => pair.First == pair.Second).Count();
        var diff = new StringBuilder($"@@ line {start + 1} @@\n");
        foreach (var line in before[start..(before.Length - end)])
        {
            diff.Append('-').Append(line).Append('\n');
        }

        foreach (var line in after[start..(after.Length - end)])
        {
            diff.Append('+').Append(line).Append('\n');
        }

        return diff.ToString();
    }

    static string? ReadOrNull(string real)
    {
        try
        {
            return File.Exists(real) ? Decode(Bytes(real)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            // An unreadable file fails when it is written; it is never silently taken as new.
            return Unreadable;
        }
    }

    static async Task<(string Text, long Length)> TextAsync(string real, CancellationToken cancellation)
    {
        var length = new FileInfo(real).Length;
        if (length > FileLimit)
        {
            throw new IOException("The file is too large.");
        }

        var bytes = await File.ReadAllBytesAsync(real, cancellation).ConfigureAwait(false);
        return (Decode(bytes), length);
    }

    static byte[] Bytes(string real) => new FileInfo(real).Length <= FileLimit
        ? File.ReadAllBytes(real)
        : throw new IOException("The file is too large.");

    static string Decode(byte[] bytes)
    {
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            throw new DecoderFallbackException("The file is not text.");
        }

        var skip = HasMark(bytes) ? 3 : 0;
        return Strict.GetString(bytes, skip, bytes.Length - skip);
    }
}
