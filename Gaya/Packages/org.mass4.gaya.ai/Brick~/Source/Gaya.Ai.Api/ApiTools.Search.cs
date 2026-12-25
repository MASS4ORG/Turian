using System.ComponentModel;

namespace Gaya.Ai.Api;

sealed partial class ApiTools
{
    const int ListLimit = 1000;
    const int MatchLimit = 200;
    const long SearchFileLimit = 1024 * 1024;

    static readonly string[] Skipped = [".git", "bin", "obj", "node_modules"];

    Task<string> ListFilesAsync([Description("Folder; empty for the working folder.")] string path = "",
        CancellationToken cancellation = default)
    {
        var real = paths.Real(path);
        return CallAsync(Call($"List {(path.Length == 0 ? "." : path)}", ToolKind.Search, real),
            Consent("List", real, false), real, false, () =>
            {
                var files = Files(real, cancellation).Take(ListLimit + 1)
                    .Select(f => Path.GetRelativePath(real, f)).ToList();
                if (files.Count > ListLimit)
                {
                    files[ListLimit] = "[cut; list a subfolder]";
                }

                return Task.FromResult((true, string.Join('\n', files)));
            }, cancellation);
    }

    Task<string> SearchTextAsync([Description("Regular expression, matched per line, ignoring case.")] string pattern,
        [Description("Folder; empty for the working folder.")] string path = "",
        CancellationToken cancellation = default)
    {
        var real = paths.Real(path);
        return CallAsync(Call($"Search {pattern}", ToolKind.Search, real), Consent("Search", real, false), real, false,
            () => Task.Run(() =>
            {
                var regex = new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
                var matches = new List<string>();
                foreach (var file in Files(real, cancellation))
                {
                    // Secret files are left out: reading one asks for it by name.
                    if (matches.Count < MatchLimit && !ToolPaths.IsSecret(file))
                    {
                        Match(file, Path.GetRelativePath(real, file), regex, matches);
                    }
                }

                return (true, matches.Count == 0 ? "No match." : string.Join('\n', matches));
            }, cancellation), cancellation);
    }

    static void Match(string file, string name, Regex regex, List<string> matches)
    {
        try
        {
            if (new FileInfo(file).Length > SearchFileLimit)
            {
                return;
            }

            var lines = Decode(File.ReadAllBytes(file)).Split('\n');
            for (var i = 0; i < lines.Length && matches.Count < MatchLimit; i++)
            {
                if (regex.IsMatch(lines[i]))
                {
                    var line = lines[i].Trim();
                    matches.Add($"{name}:{i + 1}: {(line.Length > 200 ? line[..200] : line)}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            // Binary and unreadable files are not searched.
        }
    }

    /// <summary>The files under a folder. Links are not followed: one can lead outside.</summary>
    static IEnumerable<string> Files(string folder, CancellationToken cancellation)
    {
        var pending = new Stack<string>([folder]);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.TryPop(out var current))
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var file in Directory.EnumerateFiles(current, "*", options).Order(StringComparer.Ordinal))
            {
                yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(current, "*", options)
                         .Where(static d => !Skipped.Contains(Path.GetFileName(d)))
                         .OrderDescending(StringComparer.Ordinal))
            {
                pending.Push(child);
            }
        }
    }

    Task<string> RunCommandAsync([Description("The command line for the shell.")] string command,
        CancellationToken cancellation = default)
    {
        // Every command asks: no mode runs one unseen.
        var call = Call(command, ToolKind.Execute);
        return CallAsync(call, $"Run a command in {paths.Root}", command, true, async () =>
        {
            var (code, output) = await ShellCommand.RunAsync(command, paths.Root, host.KeyVariables, CommandLimit,
                cancellation).ConfigureAwait(false);
            return (code == 0, $"{output}\n[exit code {code}]");
        }, cancellation);
    }
}
