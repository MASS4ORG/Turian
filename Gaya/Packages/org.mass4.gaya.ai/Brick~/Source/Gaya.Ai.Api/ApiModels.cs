using System.ClientModel;
using System.ClientModel.Primitives;
using Anthropic;
using Anthropic.Core;
using Anthropic.Models.Messages;
using Anthropic.Models.Models;
using OpenAI;

namespace Gaya.Ai.Api;

/// <summary>What the API says about a model.</summary>
sealed record ModelFacts(string Id, string Name)
{
    public IReadOnlyList<string> Efforts { get; init; } = [];
    public bool Thinks { get; init; }
    public long? Context { get; init; }
    public long? MaxOutput { get; init; }
}

/// <summary>Lists the models of an endpoint and makes the clients that talk to them.</summary>
static class ApiModels
{
    const long OutputLimit = 64_000;
    const long UnknownOutputLimit = 16_000;

    static readonly Dictionary<string, Effort> Levels = new()
    {
        ["low"] = Effort.Low,
        ["medium"] = Effort.Medium,
        ["high"] = Effort.High,
        ["xhigh"] = Effort.Xhigh,
        ["max"] = Effort.Max,
    };

    public static async Task<IReadOnlyList<ModelFacts>> ListAsync(Endpoint endpoint, ApiHost host,
        CancellationToken cancellation)
    {
        if (endpoint.IsAnthropic)
        {
            return Join(await ListAnthropicAsync(endpoint, host, cancellation).ConfigureAwait(false), endpoint);
        }

        try
        {
            return Join(await ListOpenAiAsync(endpoint, host, cancellation).ConfigureAwait(false), endpoint);
        }
        catch (HttpRequestException ex) when (endpoint.Models.Count > 0
                                              && ex.StatusCode is HttpStatusCode.NotFound
                                                  or HttpStatusCode.MethodNotAllowed)
        {
            // A server without a model list still answers for the models the user named.
            return Join([], endpoint);
        }
    }

    static IReadOnlyList<ModelFacts> Join(IReadOnlyList<ModelFacts> listed, Endpoint endpoint) =>
        [.. listed.Concat(endpoint.Models.Select(static id => new ModelFacts(id, id))).DistinctBy(static m => m.Id)];

    public static IChatClient Client(Endpoint endpoint, ApiHost host, string model)
    {
        if (endpoint.IsAnthropic)
        {
            return Anthropic(endpoint, host).AsIChatClient(model);
        }

        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(endpoint.BaseAddress),
            Transport = new HttpClientPipelineTransport(host.Client()),
        };
        // A server without a key still wants the header; it gets a placeholder.
        var key = endpoint.Key(host.Environment) is { Length: > 0 } set ? set : "none";
        return new OpenAIClient(new ApiKeyCredential(key), options).GetChatClient(model).AsIChatClient();
    }

    public static ChatOptions Options(Endpoint endpoint, ModelFacts model, string? effort, IList<AITool> tools,
        string instructions)
    {
        var options = new ChatOptions { ModelId = model.Id, Tools = tools, Instructions = instructions };
        var chosen = effort is not null && model.Efforts.Contains(effort) ? effort : null;
        if (!endpoint.IsAnthropic)
        {
            options.Reasoning = chosen switch
            {
                "low" => new() { Effort = ReasoningEffort.Low },
                "medium" => new() { Effort = ReasoningEffort.Medium },
                "high" => new() { Effort = ReasoningEffort.High },
                _ => null,
            };
            return options;
        }

        var limit = (int)Math.Min(model.MaxOutput ?? UnknownOutputLimit, OutputLimit);
        options.MaxOutputTokens = limit;
        options.RawRepresentationFactory = _ => new MessageCreateParams
        {
            Model = model.Id,
            MaxTokens = limit,
            Messages = [],
            CacheControl = new CacheControlEphemeral(),
            Thinking = model.Thinks
                ? (ThinkingConfigParam)new ThinkingConfigAdaptive { Display = Display.Summarized }
                : null,
            OutputConfig = chosen is null ? null : new() { Effort = Levels[chosen] },
        };
        return options;
    }

    static AnthropicClient Anthropic(Endpoint endpoint, ApiHost host) => new(new ClientOptions
    {
        // Everything explicit, so no variable or sign-in of the computer changes where the key goes.
        BaseUrl = endpoint.BaseAddress,
        ApiKey = endpoint.Key(host.Environment),
        AuthToken = null,
        HttpClient = host.Client(),
    });

    static async Task<IReadOnlyList<ModelFacts>> ListAnthropicAsync(Endpoint endpoint, ApiHost host,
        CancellationToken cancellation)
    {
        using var client = Anthropic(endpoint, host);
        var page = await client.Models.List(cancellationToken: cancellation).ConfigureAwait(false);
        var models = new List<ModelFacts>();
        await foreach (var info in page.Paginate(cancellation).ConfigureAwait(false))
        {
            models.Add(new ModelFacts(info.ID, info.DisplayName)
            {
                Context = info.MaxInputTokens,
                MaxOutput = info.MaxTokens,
                Thinks = info.Capabilities?.Thinking.Types.Adaptive.Supported == true,
                Efforts = Efforts(info.Capabilities?.Effort),
            });
        }

        return models;
    }

    static IReadOnlyList<string> Efforts(EffortCapability? effort) => effort is null
        ? []
        :
        [
            .. new (string Name, bool? Supported)[]
            {
                ("low", effort.Low.Supported), ("medium", effort.Medium.Supported), ("high", effort.High.Supported),
                ("xhigh", effort.Xhigh?.Supported), ("max", effort.Max.Supported),
            }.Where(static e => e.Supported == true).Select(static e => e.Name),
        ];

    static async Task<IReadOnlyList<ModelFacts>> ListOpenAiAsync(Endpoint endpoint, ApiHost host,
        CancellationToken cancellation)
    {
        using var client = host.Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint.BaseAddress.TrimEnd('/') + "/models");
        if (endpoint.Key(host.Environment) is { Length: > 0 } key)
        {
            request.Headers.Authorization = new("Bearer", key);
        }

        using var response = await client.SendAsync(request, cancellation).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false));
        return
        [
            .. (body?["data"] as JsonArray ?? []).OfType<JsonObject>()
                .OrderByDescending(static m => Number(m, "created"))
                .Select(Facts).Where(static m => m.Id.Length > 0),
        ];
    }

    // OpenRouter adds the name, the context and what a model accepts; other servers give only the id.
    static ModelFacts Facts(JsonObject model)
    {
        var id = model["id"]?.ToString() ?? "";
        var reasons = model["supported_parameters"] is JsonArray accepted
            && accepted.Any(static p => p?.ToString() == "reasoning");
        return new ModelFacts(id, model["name"]?.ToString() ?? id)
        {
            Context = Number(model, "context_length"),
            Efforts = reasons ? ["low", "medium", "high"] : [],
        };
    }

    static long? Number(JsonObject model, string name) =>
        model[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;
}
