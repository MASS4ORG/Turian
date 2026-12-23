namespace Gaya.Ai.Api.Tests;

/// <summary>A request as the fake server saw it.</summary>
sealed record Seen(string Method, Uri Address, string Headers, string Body)
{
    public JsonObject Json => (JsonObject)JsonNode.Parse(Body)!;
}

/// <summary>Stands in for a model API: lists models and streams the queued answers in order.</summary>
sealed class FakeApi : HttpMessageHandler
{
    public List<Seen> Requests { get; } = [];
    public Queue<(HttpStatusCode Status, string Body)> Answers { get; } = new();
    public string Models { get; set; } = """{"data":[{"id":"test-model"}]}""";

    public IEnumerable<Seen> Turns => Requests.Where(static r => r.Method == "POST");

    public void Answer(string body, HttpStatusCode status = HttpStatusCode.OK) => Answers.Enqueue((status, body));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Requests)
        {
            Requests.Add(new(request.Method.Method, request.RequestUri!, request.Headers.ToString(), body));
        }

        var (status, answer) = request.Method == HttpMethod.Get
            ? (Answers.TryPeek(out var next) && next.Status == HttpStatusCode.Unauthorized
                ? next
                : (HttpStatusCode.OK, Models))
            : Answers.Dequeue();
        var type = answer.StartsWith('{') ? "application/json" : "text/event-stream";
        var response = new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, type) };
        response.Headers.Add("retry-after-ms", "1");
        return response;
    }
}

/// <summary>The streams of the two wire formats.</summary>
static class Wire
{
    static string Event(JsonNode data, string? name = null) =>
        (name is null ? "" : $"event: {name}\n") + $"data: {data.ToJsonString()}\n\n";

    public static string OpenAi(string? text = null, (string Id, string Name, object Arguments)? call = null,
        string? reasoning = null, decimal? cost = null)
    {
        var stream = new StringBuilder();
        if (reasoning is not null)
        {
            Chunk(new JsonObject { ["role"] = "assistant", ["reasoning"] = reasoning }, null);
        }

        if (text is not null)
        {
            Chunk(new JsonObject { ["role"] = "assistant", ["content"] = text }, null);
        }

        if (call is { } tool)
        {
            var arguments = System.Text.Json.JsonSerializer.Serialize(tool.Arguments);
            Chunk(new JsonObject
            {
                ["role"] = "assistant",
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["index"] = 0,
                    ["id"] = tool.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = tool.Name, ["arguments"] = arguments },
                }),
            }, null);
        }

        Chunk([], call is null ? "stop" : "tool_calls");
        var usage = new JsonObject
        {
            ["prompt_tokens"] = 100,
            ["completion_tokens"] = 20,
            ["total_tokens"] = 120,
            ["prompt_tokens_details"] = new JsonObject { ["cached_tokens"] = 40 },
        };
        if (cost is not null)
        {
            usage["cost"] = cost;
        }

        stream.Append(Event(new JsonObject
        {
            ["id"] = "c1",
            ["object"] = "chat.completion.chunk",
            ["created"] = 1,
            ["model"] = "test-model",
            ["choices"] = new JsonArray(),
            ["usage"] = usage,
        }));
        return stream.Append("data: [DONE]\n\n").ToString();

        void Chunk(JsonObject delta, string? finish) => stream.Append(Event(new JsonObject
        {
            ["id"] = "c1",
            ["object"] = "chat.completion.chunk",
            ["created"] = 1,
            ["model"] = "test-model",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["delta"] = delta,
                ["finish_reason"] = finish,
            }),
        }));
    }

    public const string AnthropicModels = """
        {"data":[{"type":"model","id":"test-claude","display_name":"Test Claude","created_at":"2026-01-01T00:00:00Z",
        "max_input_tokens":200000,"max_tokens":32000,"capabilities":{"effort":{"supported":true,
        "low":{"supported":true},"medium":{"supported":true},"high":{"supported":true},"max":{"supported":false}},
        "thinking":{"supported":true,"types":{"adaptive":{"supported":true},"enabled":{"supported":false}}}}}],
        "has_more":false,"first_id":"test-claude","last_id":"test-claude"}
        """;

    public static string Anthropic(string? text = null, (string Id, string Name, object Arguments)? call = null,
        string? thinking = null)
    {
        var stream = new StringBuilder();
        Send("message_start", new JsonObject
        {
            ["message"] = new JsonObject
            {
                ["id"] = "m1",
                ["type"] = "message",
                ["role"] = "assistant",
                ["model"] = "test-claude",
                ["content"] = new JsonArray(),
                ["stop_reason"] = null,
                ["usage"] = new JsonObject
                {
                    ["input_tokens"] = 10,
                    ["cache_read_input_tokens"] = 5,
                    ["cache_creation_input_tokens"] = 3,
                    ["output_tokens"] = 1,
                },
            },
        });
        var index = 0;
        if (thinking is not null)
        {
            Block(new JsonObject { ["type"] = "thinking", ["thinking"] = "", ["signature"] = "" },
                new JsonObject { ["type"] = "thinking_delta", ["thinking"] = thinking },
                new JsonObject { ["type"] = "signature_delta", ["signature"] = "signed" });
        }

        if (text is not null)
        {
            Block(new JsonObject { ["type"] = "text", ["text"] = "" },
                new JsonObject { ["type"] = "text_delta", ["text"] = text });
        }

        if (call is { } tool)
        {
            var arguments = System.Text.Json.JsonSerializer.Serialize(tool.Arguments);
            Block(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = tool.Id,
                ["name"] = tool.Name,
                ["input"] = new JsonObject(),
            }, new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = arguments });
        }

        Send("message_delta", new JsonObject
        {
            ["delta"] = new JsonObject { ["stop_reason"] = call is null ? "end_turn" : "tool_use" },
            ["usage"] = new JsonObject { ["output_tokens"] = 20 },
        });
        Send("message_stop", []);
        return stream.ToString();

        void Send(string type, JsonObject data)
        {
            data["type"] = type;
            stream.Append(Event(data, type));
        }

        void Block(JsonObject start, params JsonObject[] deltas)
        {
            Send("content_block_start", new JsonObject { ["index"] = index, ["content_block"] = start });
            foreach (var delta in deltas)
            {
                Send("content_block_delta", new JsonObject { ["index"] = index, ["delta"] = delta });
            }

            Send("content_block_stop", new JsonObject { ["index"] = index++ });
        }
    }
}

/// <summary>A scratch folder, the environment and a fake API for one test.</summary>
sealed class Bench : IDisposable
{
    public const string Key = "sk-test-0123456789";

    public Bench()
    {
        Root = Directory.CreateTempSubdirectory("gaya-api-").FullName;
        Folder = Directory.CreateDirectory(Path.Combine(Root, "work")).FullName;
        History = Path.Combine(Root, "history");
        Host = new ApiHost(Api, name => Environment.GetValueOrDefault(name), History);
    }

    public string Root { get; }
    public string Folder { get; }
    public string History { get; }
    public FakeApi Api { get; } = new();
    public ApiHost Host { get; }

    public Dictionary<string, string> Environment { get; } = new()
    {
        ["ANTHROPIC_API_KEY"] = Key,
        ["OPENAI_API_KEY"] = Key,
    };

    public ApiProvider OpenAi(params ModelPrice[] prices) =>
        new(
            new("api:OpenAI API", "OpenAI API", false, "https://api.openai.com/v1", "OPENAI_API_KEY", [], prices),
            Host);

    public ApiProvider Anthropic()
    {
        Api.Models = Wire.AnthropicModels;
        return new(Endpoint.From(new AiSettings { Endpoints = [ApiPreset.All[0].Endpoint] })[0], Host);
    }

    /// <summary>Sends a message and reads up to the end of the turn, answering every request.</summary>
    public static async Task<List<AgentEvent>> TurnAsync(IAgentSession session, string text,
        string answer = "allow")
    {
        await session.SendAsync(new AgentPrompt(text, []), TestContext.Current.CancellationToken);
        var seen = new List<AgentEvent>();
        await foreach (var agentEvent in session.Events.WithCancellation(TestContext.Current.CancellationToken))
        {
            seen.Add(agentEvent);
            if (agentEvent is ApprovalRequested request)
            {
                await request.Answer(answer);
            }

            if (agentEvent is TurnEnded)
            {
                break;
            }
        }

        return seen;
    }

    public string Stored() => string.Concat(Directory.EnumerateFiles(History).Select(File.ReadAllText));

    public void Dispose() => TestFiles.Delete(Root);
}
