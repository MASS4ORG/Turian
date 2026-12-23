using System.Text.Json.Serialization;

namespace Gaya.Ai;

/// <summary>One item of a conversation's history, in order.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(UserEntry), "user")]
[JsonDerivedType(typeof(AnswerEntry), "answer")]
[JsonDerivedType(typeof(ThoughtEntry), "thought")]
[JsonDerivedType(typeof(ToolEntry), "tool")]
[JsonDerivedType(typeof(PlanEntry), "plan")]
[JsonDerivedType(typeof(NoticeEntry), "notice")]
[JsonDerivedType(typeof(TurnEntry), "turn")]
public abstract class ChatEntry;

/// <summary>A message the user sent.</summary>
/// <param name="text">What the user wrote.</param>
/// <param name="files">The attached files' absolute paths.</param>
/// <param name="at">When it was sent.</param>
public sealed class UserEntry(string text, IReadOnlyList<string> files, DateTimeOffset at) : ChatEntry
{
    /// <summary>What the user wrote.</summary>
    public string Text => text;

    /// <summary>The attached files' absolute paths.</summary>
    public IReadOnlyList<string> Files => files;

    /// <summary>When it was sent.</summary>
    public DateTimeOffset At => at;
}

/// <summary>Text of the agent that grows while it arrives.</summary>
public abstract class StreamedEntry : ChatEntry
{
    readonly StringBuilder builder = new();
    string? cache;

    private protected StreamedEntry(string messageId, string text)
    {
        MessageId = messageId;
        builder.Append(text);
    }

    /// <summary>Groups the pieces of one message.</summary>
    public string MessageId { get; }

    /// <summary>The text so far; a new instance whenever it grew.</summary>
    public string Text => cache ??= builder.ToString();

    internal void Append(string text)
    {
        builder.Append(text);
        cache = null;
    }
}

/// <summary>Text of an answer.</summary>
/// <param name="messageId">Groups the pieces of one message.</param>
/// <param name="text">The text so far.</param>
public sealed class AnswerEntry(string messageId, string text) : StreamedEntry(messageId, text);

/// <summary>Reasoning of the agent.</summary>
/// <param name="messageId">Groups the pieces of one thought.</param>
/// <param name="text">The text so far.</param>
public sealed class ThoughtEntry(string messageId, string text) : StreamedEntry(messageId, text);

/// <summary>A tool the agent used, in its latest state.</summary>
/// <param name="call">The call.</param>
public sealed class ToolEntry(ToolCall call) : ChatEntry
{
    /// <summary>The latest state of the call.</summary>
    [JsonInclude]
    public ToolCall Call { get; internal set; } = call;
}

/// <summary>The agent's plan, in its latest state for one turn.</summary>
/// <param name="steps">The steps.</param>
public sealed class PlanEntry(IReadOnlyList<PlanStep> steps) : ChatEntry
{
    /// <summary>The whole plan.</summary>
    [JsonInclude]
    public IReadOnlyList<PlanStep> Steps { get; internal set; } = steps;
}

/// <summary>A message of the agent program or the studio about the conversation.</summary>
/// <param name="text">The message.</param>
/// <param name="isError">Whether something went wrong.</param>
public sealed class NoticeEntry(string text, bool isError) : ChatEntry
{
    /// <summary>The message.</summary>
    public string Text => text;

    /// <summary>Whether something went wrong.</summary>
    public bool IsError => isError;
}

/// <summary>The end of one answer.</summary>
/// <param name="duration">How long it took.</param>
/// <param name="outcome">How it ended.</param>
/// <param name="error">What went wrong, or null.</param>
public sealed class TurnEntry(TimeSpan duration, TurnOutcome outcome, string? error) : ChatEntry
{
    /// <summary>How long the answer took.</summary>
    public TimeSpan Duration => duration;

    /// <summary>How it ended.</summary>
    public TurnOutcome Outcome => outcome;

    /// <summary>What went wrong, or null.</summary>
    public string? Error => error;

    /// <summary>The tokens and cost the answer used, or null when the agent reported none.</summary>
    [JsonInclude]
    public TokenUsage? Usage { get; internal set; }
}
