using Microsoft.Extensions.AI;

namespace Gaya.Ai.Api.Tests;

/// <summary>What the tools may touch, and when they ask.</summary>
public sealed class ToolTests : IDisposable
{
    readonly Bench bench = new();
    readonly FakeGate gate = new();
    readonly ApiTools tools;

    /// <summary>A working folder with one file and a neighbor outside it.</summary>
    public ToolTests()
    {
        tools = new ApiTools(new ToolPaths(bench.Folder), gate, bench.Host);
        File.WriteAllText(In("a.txt"), "one\ntwo\ntwo\n");
        File.WriteAllText(Out("outside.txt"), "far needle");
    }

    /// <inheritdoc />
    public void Dispose() => bench.Dispose();

    string In(string name) => Path.Combine(bench.Folder, name);

    string Out(string name) => Path.Combine(bench.Root, name);

    async Task<string> CallAsync(string tool, params (string Name, object Value)[] arguments)
    {
        var function = tools.All.OfType<AIFunction>().Single(f => f.Name == tool);
        var result = await function.InvokeAsync(
            new AIFunctionArguments(arguments.ToDictionary(static a => a.Name, static a => (object?)a.Value)),
            TestContext.Current.CancellationToken);
        return result?.ToString() ?? "";
    }

    /// <summary>Dots, absolute paths and links all lead outside, and outside always asks.</summary>
    [Fact]
    public async Task PathsThatLeaveTheFolderAlwaysAsk()
    {
        gate.Mode = "edit";
        gate.Allow = false;
        List<string> ways = ["../outside.txt", Out("outside.txt"), "sub/../../outside.txt"];
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(In("link"), Out("outside.txt"));
            Directory.CreateSymbolicLink(In("up"), bench.Root);
            File.CreateSymbolicLink(In("dangling"), Out("not-yet"));
            ways.AddRange(["link", "up/outside.txt", "dangling"]);
        }

        foreach (var way in ways)
        {
            gate.Asked.Clear();
            Assert.Equal("The user refused this.", await CallAsync("write_file", ("path", way), ("content", "x")));
            Assert.Contains("OUTSIDE", Assert.Single(gate.Asked), StringComparison.Ordinal);
        }

        var token = TestContext.Current.CancellationToken;
        Assert.Equal("The user refused this.",
            await CallAsync("edit_file", ("path", "../outside.txt"), ("old_text", "no"), ("new_text", "x")));
        Assert.Equal("far needle", await File.ReadAllTextAsync(Out("outside.txt"), token));
        Assert.False(File.Exists(Out("not-yet")));
        var found = await CallAsync("search_text", ("pattern", "needle"));
        Assert.DoesNotContain("far", found, StringComparison.Ordinal);
        Assert.Equal("The user refused this.", await CallAsync("list_files", ("path", "..")));
    }

    /// <summary>Which calls ask in each mode.</summary>
    [Theory]
    [InlineData("plan", "a.txt", false)]
    [InlineData("ask", "a.txt", true)]
    [InlineData("edit", "a.txt", false)]
    [InlineData("edit", ".env", true)]
    [InlineData("edit", ".git/hooks/pre-commit", true)]
    [InlineData("edit", "keys/server.pem", true)]
    public async Task WritesAskByMode(string mode, string path, bool asks)
    {
        gate.Mode = mode;

        var result = await CallAsync("write_file", ("path", path), ("content", "new"));

        Assert.Equal(asks, gate.Asked.Count > 0);
        Assert.Equal(mode == "plan", result.StartsWith("Refused", StringComparison.Ordinal));
    }

    /// <summary>Commands ask in every mode that runs them; secrets are read only with consent.</summary>
    [Fact]
    public async Task CommandsAndSecretReadsAsk()
    {
        await File.WriteAllTextAsync(In(".env"), "needle=1", TestContext.Current.CancellationToken);
        gate.Mode = "edit";
        gate.Allow = false;

        await CallAsync("run_command", ("command", "echo\r hidden"));
        await CallAsync("read_file", ("path", ".env"));
        Assert.Equal("No match.", await CallAsync("search_text", ("pattern", "needle")));
        Assert.Equal("two\ntwo", await CallAsync("read_file", ("path", "a.txt"), ("first_line", 2), ("lines", 2)));

        Assert.Equal(2, gate.Asked.Count);
        Assert.Contains("\\x0d", gate.Details[0], StringComparison.Ordinal);
    }

    /// <summary>An edit replaces one exact piece and keeps the line ends and the byte order mark.</summary>
    [Fact]
    public async Task EditNeedsAUniquePiece()
    {
        var token = TestContext.Current.CancellationToken;
        Assert.Contains("more than once", await Edit("two", "2"), StringComparison.Ordinal);
        Assert.Contains("not found", await Edit("three", "3"), StringComparison.Ordinal);
        Assert.Empty(gate.Asked);

        await File.WriteAllTextAsync(In("a.txt"), "one\r\ntwo\r\n", new UTF8Encoding(true), token);
        Assert.StartsWith("Saved", await Edit("one\ntwo", "1\n2"), StringComparison.Ordinal);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "1\r\n2\r\n"u8], await File.ReadAllBytesAsync(In("a.txt"), token));

        await File.WriteAllBytesAsync(In("a.txt"), [0, 1, 2], token);
        Assert.Contains("not readable text", await CallAsync("write_file", ("path", "a.txt"), ("content", "x")),
            StringComparison.Ordinal);

        Task<string> Edit(string old, string next) =>
            CallAsync("edit_file", ("path", "a.txt"), ("old_text", old), ("new_text", next));
    }

    /// <summary>Build and dependency folders are left out; a broken pattern is told.</summary>
    [Fact]
    public async Task ListAndSearchSkipBuildFolders()
    {
        foreach (var folder in new[] { ".git", "bin", "obj", "node_modules", "src" })
        {
            Directory.CreateDirectory(In(folder));
            await File.WriteAllTextAsync(In($"{folder}/f.txt"), "needle", TestContext.Current.CancellationToken);
        }

        await File.WriteAllBytesAsync(In("binary"), [0, 1], TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(In("big"), new string('n', (1024 * 1024) + 1),
            TestContext.Current.CancellationToken);
        Assert.DoesNotContain("big", await CallAsync("search_text", ("pattern", "nnnn|needle")),
            StringComparison.Ordinal);
        File.Delete(In("binary"));
        File.Delete(In("big"));

        var listed = await CallAsync("list_files");

        Assert.Equal(["a.txt", $"src{Path.DirectorySeparatorChar}f.txt"], listed.Split('\n'));
        Assert.StartsWith("src", await CallAsync("search_text", ("pattern", "NEEDLE")), StringComparison.Ordinal);
        Assert.StartsWith("Error", await CallAsync("search_text", ("pattern", "(")), StringComparison.Ordinal);
        Assert.StartsWith("Error", await CallAsync("read_file", ("path", "missing")), StringComparison.Ordinal);
    }

    /// <summary>Commands get no API key, their output is bounded and hides a key, and time runs out.</summary>
    [Fact]
    public async Task CommandsAreBoundedAndGetNoKey()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a Unix shell.");
        var (code, output) = await ShellCommand.RunAsync("echo ${HOME:-gone}; echo err >&2; exit 3", bench.Folder,
            ["HOME"], TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(3, code);
        Assert.Contains("gone", output, StringComparison.Ordinal);
        Assert.Contains("err", output, StringComparison.Ordinal);

        Assert.Contains("[key]", await CallAsync("run_command", ("command", $"echo {Bench.Key}")),
            StringComparison.Ordinal);
        var large = await CallAsync("run_command", ("command", "head -c 100000 /dev/zero | tr '\\0' x"));
        Assert.InRange(large.Length, 1, ShellCommand.OutputLimit + 100);

        tools.CommandLimit = TimeSpan.FromMilliseconds(200);
        Assert.Contains("Stopped after", await CallAsync("run_command", ("command", "sleep 60")),
            StringComparison.Ordinal);
    }

    /// <summary>Cancelling a command ends its children too.</summary>
    [Fact]
    public async Task InterruptKillsTheProcessTree()
    {
        Assert.SkipWhen(!OperatingSystem.IsLinux(), "Reads /proc.");
        using var stop = new CancellationTokenSource();
        var running = ShellCommand.RunAsync("sleep 60 & echo $! > pid; wait", bench.Folder, [],
            TimeSpan.FromMinutes(1), stop.Token);
        var file = In("pid");
        while (!File.Exists(file) || new FileInfo(file).Length == 0)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        var child = (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).Trim();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Alive(child) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.False(Alive(child));

        static bool Alive(string pid)
        {
            try
            {
                return !File.ReadAllText($"/proc/{pid}/stat").Contains(") Z ", StringComparison.Ordinal);
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    sealed class FakeGate : IToolGate
    {
        public string Mode { get; set; } = "ask";
        public bool Allow { get; set; } = true;
        public List<string> Asked { get; } = [];
        public List<string> Details { get; } = [];

        public void Show(ToolCall call)
        {
        }

        public Task<bool> ApproveAsync(string toolCallId, string title, string detail, CancellationToken cancellation)
        {
            Asked.Add(title);
            Details.Add(detail);
            return Task.FromResult(Allow);
        }
    }
}
