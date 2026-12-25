using Microsoft.Agents.AI;

namespace Gaya.Ai.Api;

sealed partial class ApiSession
{
    /// <summary>What one answer gathered so far.</summary>
    sealed class Answer(string turnId)
    {
        public List<ChatResponseUpdate> Updates { get; } = [];
        public int Step { get; set; }
        public ChatFinishReason? Finish { get; set; }
        public string MessageId => $"{turnId}-{Step}";
    }

    async Task TurnAsync(ChatMessage message, CancellationToken cancellation)
    {
        var answer = new Answer(Guid.NewGuid().ToString("N"));
        var before = record.Messages.Count;
        record.Messages.Add(message);
        var outcome = TurnOutcome.Completed;
        string? error = null;
        try
        {
            await RunAsync(answer, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested)
        {
            _ = ex;
            outcome = TurnOutcome.Interrupted;
        }
        catch (Exception ex)
        {
            // Whatever goes wrong ends the turn; otherwise the conversation would stay busy.
            outcome = TurnOutcome.Failed;
            var endpoint = provider.Endpoint;
            error = ApiErrors.Explain(ex, endpoint, endpoint.Key(host.Environment)).Message;
        }

        if (answer.Finish == ChatFinishReason.ContentFilter)
        {
            (outcome, error) = (TurnOutcome.Failed, "The model refused to answer.");
        }

        // A message that got no answer, or a refused one, would poison every later request.
        var refused = answer.Finish == ChatFinishReason.ContentFilter;
        if (refused || (outcome == TurnOutcome.Failed && answer.Updates.Count == 0))
        {
            record.Messages.RemoveRange(before, record.Messages.Count - before);
        }
        else
        {
            record.Messages.AddRange(Kept(answer.Updates));
        }

        try
        {
            store.Save(id, record);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Emit(new NoticeAdded($"The conversation could not be saved: {ex.Message}", true));
        }

        lock (gate)
        {
            answering = false;
            Emit(new TurnEnded(outcome, error));
        }
    }

    async Task RunAsync(Answer answer, CancellationToken cancellation)
    {
        var endpoint = provider.Endpoint;
        var model = await provider.ModelAsync(record.Model, cancellation).ConfigureAwait(false);
        using var client = ApiModels.Client(endpoint, host, model.Id);
        var agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            ChatOptions = ApiModels.Options(endpoint, model, record.Effort, tools.All, instructions),
        });
        var price = endpoint.Prices.FirstOrDefault(p => p.Model == model.Id);
        await foreach (var update in agent.RunStreamingAsync(record.Messages.ToList(), cancellationToken: cancellation)
                           .ConfigureAwait(false))
        {
            var chat = update.AsChatResponseUpdate();
            var raw = update.RawRepresentation as ChatResponseUpdate ?? chat;
            answer.Updates.Add(chat);
            answer.Finish = chat.FinishReason ?? answer.Finish;
            Forward(answer, chat, raw, model, price);
        }

        cancellation.ThrowIfCancellationRequested();
        if (answer.Finish == ChatFinishReason.Length)
        {
            Emit(new NoticeAdded("The answer was cut at the model's output limit.", true));
        }
    }

    void Forward(Answer answer, ChatResponseUpdate update, ChatResponseUpdate raw, ModelFacts model,
        ModelPrice? price)
    {
        if (!provider.Endpoint.IsAnthropic && ApiUsage.Reasoning(raw) is { Length: > 0 } reasoning)
        {
            Emit(new ThoughtAdded(answer.MessageId, reasoning));
        }

        foreach (var content in update.Contents)
        {
            Forward(answer, content, raw, model, price);
        }
    }

    void Forward(Answer answer, AIContent content, ChatResponseUpdate raw, ModelFacts model, ModelPrice? price)
    {
        switch (content)
        {
            case TextContent { Text.Length: > 0 } text:
                Emit(new TextAdded(answer.MessageId, text.Text));
                break;
            case TextReasoningContent { Text.Length: > 0 } thought:
                Emit(new ThoughtAdded(answer.MessageId, thought.Text));
                break;
            case FunctionResultContent:
                answer.Step++;
                break;
            case UsageContent used:
                Report(ApiUsage.Count(used.Details, price, ApiUsage.Cost(raw)), model);
                break;
        }
    }

    void Report(TokenUsage usage, ModelFacts model)
    {
        Emit(new UsageAdded(model.Id, usage));
        if (model.Context is { } size)
        {
            Emit(new ContextChanged(usage.Total, size));
        }
    }

    /// <summary>
    /// The messages of an answer in a form every API accepts again: each tool call has a result, and reasoning cut off
    /// before its signature is left out.
    /// </summary>
    IEnumerable<ChatMessage> Kept(List<ChatResponseUpdate> updates)
    {
        var messages = updates.ToChatResponse().Messages;
        var answered = messages.SelectMany(static m => m.Contents).OfType<FunctionResultContent>()
            .Select(static r => r.CallId).ToHashSet();
        var anthropic = provider.Endpoint.IsAnthropic;
        foreach (var message in messages)
        {
            var contents = message.Contents.Where(c => c is not UsageContent
                && !(anthropic && c is TextReasoningContent { ProtectedData: null })).ToList();
            if (contents.Count == 0)
            {
                continue;
            }

            message.Contents = contents;
            yield return message;
            if (Unanswered(contents, answered) is { } results)
            {
                yield return results;
            }
        }
    }

    static ChatMessage? Unanswered(List<AIContent> contents, HashSet<string> answered)
    {
        List<AIContent> results =
        [
            .. contents.OfType<FunctionCallContent>().Where(c => !answered.Contains(c.CallId))
                .Select(static c => new FunctionResultContent(c.CallId, "Interrupted; the tool may have partly run.")),
        ];
        return results.Count > 0 ? new ChatMessage(ChatRole.Tool, results) : null;
    }
}
