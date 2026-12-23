using System.Diagnostics;
using System.Text.Json;

namespace Gaya.Ai.Tests;

/// <summary>Against the agents installed here: handshake, choices and plan usage, never a prompt.</summary>
[Collection("Serial")]
public sealed class LiveTests
{
    /// <summary>Lists the chats of the folder in GAYA_AI_LIVE_FOLDER and reads the newest; changes nothing.</summary>
    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("opencode")]
    public async Task ReadsItsOwnHistory(string id)
    {
        var folder = Environment.GetEnvironmentVariable("GAYA_AI_LIVE_FOLDER");
        Assert.SkipWhen(string.IsNullOrEmpty(folder), "Set GAYA_AI_LIVE_FOLDER.");
        var cancel = TestContext.Current.CancellationToken;
        var history = AgentProviders.Create(new AiSettings()).Single(p => p.Id == id).History!;
        var watch = Stopwatch.StartNew();

        var chats = await history.ListAsync(folder!, cancel);
        var listed = watch.ElapsedMilliseconds;
        foreach (var chat in chats.Take(4))
        {
            watch.Restart();
            var entries = await history.ReadAsync(folder!, chat.SessionId, cancel);
            var size = JsonSerializer.Serialize(entries).Length / 1024;
            TestContext.Current.TestOutputHelper!.WriteLine($"{id} chats={chats.Count} in {listed} ms; "
                + $"{entries.Count} entries, {entries.Count(static e => e is UserEntry)} messages, {size} KB "
                + $"in {watch.ElapsedMilliseconds} ms");
            Assert.NotEmpty(entries);
        }
    }

    /// <summary>Handshake catalog and quota.</summary>
    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("opencode")]
    public async Task HandshakeCatalogAndQuota(string id)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GAYA_AI_LIVE") == "1", "Set GAYA_AI_LIVE=1.");
        var cancel = TestContext.Current.CancellationToken;
        var provider = AgentProviders.Create(new AiSettings()).Single(p => p.Id == id);
        using var folder = new TempFolder();

        var status = await provider.GetStatusAsync(cancel);
        Assert.SkipWhen(status.Availability == AgentAvailability.NotInstalled, $"{id} is not installed.");
        Assert.True(status.Availability == AgentAvailability.Ready, status.Message);
        var catalog = await provider.GetCatalogAsync(folder.Path, cancel);
        var quota = await provider.GetQuotaAsync(cancel);

        Assert.NotEmpty(catalog.Models);
        var windows = string.Join(", ", quota?.Windows.Select(w => $"{w.Name} {w.UsedPercent}%") ?? []);
        TestContext.Current.TestOutputHelper!.WriteLine(
            $"{id} {status.Version} plan={status.Plan} models={catalog.Models.Count} modes={catalog.Modes.Count} "
            + $"quota=[{windows}]");
    }
}
