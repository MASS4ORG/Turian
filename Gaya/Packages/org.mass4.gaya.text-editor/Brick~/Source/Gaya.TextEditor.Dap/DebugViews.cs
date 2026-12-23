namespace Gaya.TextEditor.Dap;

/// <summary>Where debugging is, as the toolbar and commands see it.</summary>
public enum DebugPhase
{
    /// <summary>Nothing runs.</summary>
    Idle,

    /// <summary>The task, the adapter or the program is being started.</summary>
    Starting,

    /// <summary>The program runs.</summary>
    Running,

    /// <summary>The program is stopped and can be inspected.</summary>
    Stopped,

    /// <summary>The session is being ended.</summary>
    Stopping,
}

/// <summary>A thread of the program with its stack once that is known.</summary>
/// <param name="Id">The adapter's id for the thread.</param>
/// <param name="Name">The name to show.</param>
/// <param name="Frames">The frames, innermost first, or null while they have not been asked for.</param>
/// <param name="IsCurrent">Whether the program stopped on this thread.</param>
public sealed record ThreadView(int Id, string Name, IReadOnlyList<DapStackFrame>? Frames, bool IsCurrent);

/// <summary>Where the program stopped, which the editor shows.</summary>
/// <param name="Path">The source file.</param>
/// <param name="Line">The one-based line.</param>
/// <param name="Column">The one-based column.</param>
public readonly record struct ExecutionLocation(string Path, int Line, int Column);

/// <summary>A line of the debug console.</summary>
/// <param name="Category">What it is: an adapter's output category, or <c>input</c>, <c>result</c> or <c>error</c> for the prompt.</param>
/// <param name="Text">The text without its line end.</param>
public sealed record ConsoleLine(string Category, string Text);

/// <summary>A variable, scope or evaluation result whose children are read from the adapter when asked for, one level at a time.
/// A node is good only until the program runs again.</summary>
public sealed class VariableNode
{
    /// <summary>A node.</summary>
    /// <param name="id">Unique in the tree, as the tree control needs.</param>
    /// <param name="name">The name to show.</param>
    /// <param name="value">The value as text.</param>
    /// <param name="type">The type, or null.</param>
    /// <param name="reference">The adapter's number for its children, or zero when it has none.</param>
    /// <param name="evaluateName">An expression that gives it, or null.</param>
    public VariableNode(string id, string name, string value, string? type, int reference, string? evaluateName = null)
    {
        Id = id;
        Name = name;
        Value = value;
        Type = type;
        VariablesReference = reference;
        EvaluateName = evaluateName;
    }

    /// <summary>The id the tree control keeps expansion by.</summary>
    public string Id { get; }

    /// <summary>The name.</summary>
    public string Name { get; }

    /// <summary>The value as text.</summary>
    public string Value { get; internal set; }

    /// <summary>The type, or null.</summary>
    public string? Type { get; }

    /// <summary>The adapter's number for the children, or zero.</summary>
    public int VariablesReference { get; }

    /// <summary>An expression that gives the variable, or null.</summary>
    public string? EvaluateName { get; }

    /// <summary>Whether the adapter says reading the children is slow, so they are read only when the user opens the node.</summary>
    public bool IsExpensive { get; init; }

    /// <summary>Whether the node can be expanded.</summary>
    public bool HasChildren => VariablesReference > 0;

    /// <summary>The children once read, or null before.</summary>
    public IReadOnlyList<VariableNode>? Children { get; internal set; }

    /// <summary>Whether the children are being read.</summary>
    public bool IsLoading { get; internal set; }

    /// <summary>Why the children could not be read, or null.</summary>
    public string? Error { get; internal set; }

    /// <summary>The row's text: the name and, when there is one, the value.</summary>
    public string Label => Value.Length == 0 ? Name : $"{Name} = {Value}";
}

/// <summary>A watch expression and what it last evaluated to.</summary>
public sealed class WatchEntry
{
    /// <summary>A watch.</summary>
    /// <param name="expression">The expression to evaluate.</param>
    public WatchEntry(string expression) => Expression = expression;

    /// <summary>The expression.</summary>
    public string Expression { get; internal set; }

    /// <summary>The value as text, or null while there is none.</summary>
    public string? Value { get; internal set; }

    /// <summary>The adapter's error message when the evaluation failed.</summary>
    public string? Error { get; internal set; }

    /// <summary>The value as a node to expand, or null when it has no children or no value.</summary>
    public VariableNode? Node { get; internal set; }
}
