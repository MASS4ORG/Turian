using Gaya.Host;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Gaya.Ai.Api.Tests;

/// <summary>Which providers the settings give and when they can be used.</summary>
public sealed class ProviderTests : IDisposable
{
    readonly Bench bench = new();

    /// <inheritdoc />
    public void Dispose() => bench.Dispose();

    /// <summary>The plugin adds the source, which offers what the user added and nothing before that.</summary>
    [Fact]
    public void ThePluginRegistersTheSource()
    {
        using var application = PluginHost.Load([typeof(AiPlugin).Assembly, typeof(AiApiPlugin).Assembly],
            NullLogger.Instance);

        var source = Assert.Single(application.Services.GetServices<IAgentProviderSource>());

        Assert.Empty(source.Providers);
    }

    /// <summary>The studio scans the plugin before the dependencies can be resolved, so it must name none.</summary>
    [Fact]
    public void ThePluginAssemblyNamesNoThirdPartyAssembly() =>
        Assert.All(typeof(AiApiPlugin).Assembly.GetReferencedAssemblies(), static name =>
            Assert.DoesNotContain(
                ["Anthropic", "OpenAI", "Microsoft.Agents", "Microsoft.Extensions.AI", "System.Client"],
                part => name.Name!.StartsWith(part, StringComparison.Ordinal)));

    /// <summary>The dependencies are found in the subfolder, and nothing else is claimed.</summary>
    [Fact]
    public void DependenciesResolveFromTheirFolder()
    {
        var context = new System.Runtime.Loader.AssemblyLoadContext("api", isCollectible: true);

        var found = AiApiPlugin.Resolve(context, AppContext.BaseDirectory, new("Anthropic"));

        Assert.Equal("Anthropic", found?.GetName().Name);
        Assert.Null(AiApiPlugin.Resolve(context, AppContext.BaseDirectory, new("Missing")));
        context.Unload();
    }

    /// <summary>An added API becomes a provider, and the ones that did not change stay the same.</summary>
    [Fact]
    public void TheSourceFollowsTheUsersSettings()
    {
        var settings = Substitute.For<IEditorSettings>();
        var user = new AiSettings { Endpoints = [ApiPreset.All[0].Endpoint] };
        using var source = new ApiProviderSource(user, settings, bench.Host);
        var changes = 0;
        source.Changed += () => changes++;
        var anthropic = Assert.Single(source.Providers);
        Assert.Equal(("api:Anthropic API", Icons.AiAnthropic), (anthropic.Id, anthropic.Icon));

        settings.Changed += Raise.Event<Action>();
        Assert.Equal(0, changes);

        user.Endpoints.Add(new("Mine", "http://127.0.0.1:1/v1"));
        settings.Changed += Raise.Event<Action>();

        Assert.Equal(1, changes);
        Assert.Equal("api:Mine", source.Providers[^1].Id);
        Assert.Same(anthropic, source.Providers[0]);
    }

    /// <summary>A key goes over https or to this computer only, and its variable is named when missing.</summary>
    [Theory]
    [InlineData("https://example.com/v1", "MISSING", "Set the environment variable MISSING")]
    [InlineData("http://example.com/v1", "OPENAI_API_KEY", "https")]
    [InlineData("https://user:pass@example.com/v1", "", "https")]
    [InlineData("not an address", "", "https")]
    [InlineData("https://example.com/v1", "sk-pasted-by-mistake", "name of an environment variable")]
    [InlineData("http://localhost:11434/v1", "", null)]
    [InlineData("http://[::1]:1234/v1", "OPENAI_API_KEY", null)]
    public async Task StatusExplainsWhatIsWrong(string address, string variable, string? expected)
    {
        var provider = new ApiProvider(new("api:x", "X", false, address, variable, [], []), bench.Host);

        var status = await provider.GetStatusAsync(TestContext.Current.CancellationToken);

        if (expected is null)
        {
            Assert.Equal(AgentAvailability.Ready, status.Availability);
            return;
        }

        Assert.Equal(AgentAvailability.NotInstalled, status.Availability);
        Assert.Contains(expected, status.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-pasted", status.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<AgentException>(() =>
            provider.StartAsync(bench.Folder, null, new AgentChoices(), TestContext.Current.CancellationToken));
        Assert.Empty(bench.Api.Requests);
    }

    /// <summary>OpenRouter's extras give names and efforts; the user's own models are added.</summary>
    [Fact]
    public async Task TheModelListComesFromTheServerAndTheSettings()
    {
        var token = TestContext.Current.CancellationToken;
        bench.Api.Models = """
            {"data":[{"id":"old","created":1},{"id":"new","name":"New","created":2,"context_length":1000,
            "supported_parameters":["reasoning"]}]}
            """;

        var listed = (await bench.OpenAi().GetCatalogAsync(bench.Folder, token)).Models;
        var chosen = new ApiProvider(
            new("api:x", "X", false, "https://x.test/v1", "", ["old", "mine"], []), bench.Host);

        Assert.Equal(["new", "old"], listed.Select(static m => m.Id));
        Assert.Equal(("New", 3, true), (listed[0].Name, listed[0].Efforts.Count, listed[0].IsDefault));
        Assert.Equal(["new", "old", "mine"],
            (await chosen.GetCatalogAsync(bench.Folder, token)).Models.Select(static m => m.Id));
        Assert.DoesNotContain("Authorization", bench.Api.Requests[^1].Headers, StringComparison.Ordinal);
    }
}
