using System.ComponentModel;

namespace Gaya.TextEditor.Lsp.Tests;

public sealed class LanguageServerProcessTests
{
    static readonly string Dotnet =
        Environment.ProcessPath is { } path && Path.GetFileNameWithoutExtension(path) == "dotnet" ? path : "dotnet";

    /// <summary>A program that reads input until it ends and writes it sorted; every platform has one.</summary>
    static string Sorter => "sort";

    [Fact]
    public async Task TheOutputOfTheProcessIsReadableAndItsEndIsReported()
    {
        await using var process = LanguageServerProcess.Start(Launch(Dotnet, "--version"), static _ => { });

        using var reader = new StreamReader(process.Input, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
        await process.Exited.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        Assert.Matches(@"^\d+\.\d+\.\d+", text);
    }

    [Fact]
    public async Task TheErrorLinesOfTheProcessAreForwarded()
    {
        var lines = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var environment = new Dictionary<string, string> { ["GAYA_TEST"] = "1" };
        var launch = new ProcessLaunch(Dotnet, ["gaya-no-such-command"], Path.GetTempPath(), environment);
        await using var process = LanguageServerProcess.Start(launch, line => lines.TrySetResult(line));

        Assert.False(string.IsNullOrWhiteSpace(await lines.Task.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken)));
        await process.Exited.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task InputWrittenToTheProcessComesBackThroughItsOutput()
    {
        await using var process = LanguageServerProcess.Start(Launch(Sorter), static _ => { });

        await process.Output.WriteAsync("b\r\na\r\n"u8.ToArray(), TestContext.Current.CancellationToken);
        await process.Output.DisposeAsync();
        using var reader = new StreamReader(process.Input, Encoding.UTF8);
        var text = (await reader.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken)).Replace("\r\n", "\n");

        Assert.Equal("a\nb\n", text);
    }

    [Fact]
    public async Task DisposingKillsAProcessThatKeepsRunning()
    {
        var process = LanguageServerProcess.Start(Launch(Sorter), static _ => { });
        Assert.False(process.Exited.IsCompleted);

        await process.DisposeAsync();
        await process.DisposeAsync();

        Assert.True(process.Exited.IsCompleted);
    }

    [Fact]
    public async Task TheFactoryStartsAProcessAndHonorsCancellation()
    {
        var factory = new ProcessTransportFactory();
        var launch = Launch(Dotnet, "--version");
        await using var transport = await factory.StartAsync(launch, static _ => { }, CancellationToken.None);
        await transport.Exited.WaitAsync(FakeServer.Patience, TestContext.Current.CancellationToken);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(
            () => factory.StartAsync(launch, static _ => { }, cancelled.Token));
    }

    [Fact]
    public void AProgramThatDoesNotExistCannotBeStarted()
    {
        Assert.Throws<Win32Exception>(static () =>
            LanguageServerProcess.Start(Launch("gaya-no-such-program"), static _ => { }));
    }

    static ProcessLaunch Launch(string program, params string[] arguments) => new(program, arguments, null, null);
}
