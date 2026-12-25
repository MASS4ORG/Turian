using DocumentChange = Guinevere.DocumentChange;

namespace Gaya.TextEditor.Dap;

/// <summary>One open text document as the debugger sees it: it mirrors its file's breakpoints in the gutter, tells the store
/// about gutter clicks and about edits that move lines, marks the line the program stopped on and answers hover requests with the
/// value under the pointer while the program is stopped.</summary>
sealed class DebugDocument : IDisposable
{
    readonly DebugController controller;
    readonly BreakpointMenu menu;
    readonly ITextDocumentHost host;
    readonly TextEditorState state;
    readonly string path;
    readonly Dictionary<int, int> breakpointOfMarker = [];
    int stamp;
    (int Stamp, ExecutionLocation? Here, bool Active) shown = (-1, null, false);
    int knownVersion;
    bool applying;
    bool disposed;

    public DebugDocument(DebugController controller, BreakpointMenu menu, ITextDocumentHost host)
    {
        this.controller = controller;
        this.menu = menu;
        this.host = host;
        state = host.State;
        path = host.SourcePath;
        host.ShowBreakpointGutter(true);
        controller.Breakpoints.Changed += OnStoreChanged;
        state.Breakpoints.Changed += OnMarkersChanged;
        state.Document.Changed += OnDocumentChanged;
        state.GutterMenuRequested += OnGutterMenu;
        Update();
    }

    /// <summary>The kind of glyph a breakpoint gets.</summary>
    internal static string KindOf(SourceBreakpoint breakpoint, bool sessionActive)
    {
        if (!breakpoint.Enabled)
        {
            return LineDecorationKinds.BreakpointDisabled;
        }

        if (!string.IsNullOrEmpty(breakpoint.LogMessage))
        {
            return LineDecorationKinds.BreakpointLogpoint;
        }

        if (!string.IsNullOrEmpty(breakpoint.Condition) || !string.IsNullOrEmpty(breakpoint.HitCondition))
        {
            return LineDecorationKinds.BreakpointConditional;
        }

        return sessionActive && !breakpoint.Verified
            ? LineDecorationKinds.BreakpointUnverified
            : LineDecorationKinds.Breakpoint;
    }

    public void Update()
    {
        if (disposed)
        {
            return;
        }

        EnsureHover();
        ExecutionLocation? here = controller.Execution is { } execution && SourcePaths.Same(execution.Path, path)
            ? execution
            : null;
        var current = (Volatile.Read(ref stamp), here, controller.IsActive);
        if (current != shown)
        {
            shown = current;
            Rebuild(here);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        controller.Breakpoints.Changed -= OnStoreChanged;
        state.Breakpoints.Changed -= OnMarkersChanged;
        state.Document.Changed -= OnDocumentChanged;
        state.GutterMenuRequested -= OnGutterMenu;
        if (state.Language.Hover is DebugHoverProvider ours)
        {
            state.Language = state.Language with { Hover = ours.Inner };
        }

        host.ShowBreakpointGutter(false);
        applying = true;
        state.Breakpoints.Clear();
        state.Decorations.Clear();
        applying = false;
    }

    // Puts the debugger's hover in front of the language's, again when a language service replaced the providers.
    void EnsureHover()
    {
        if (state.Language.Hover is not DebugHoverProvider)
        {
            state.Language = state.Language with { Hover = new DebugHoverProvider(controller, state.Language.Hover) };
        }
    }

    void Rebuild(ExecutionLocation? here)
    {
        applying = true;
        try
        {
            state.Breakpoints.Clear();
            state.Decorations.Clear();
            breakpointOfMarker.Clear();
            var active = controller.IsActive;
            var lines = state.Document.Buffer.LineCount;
            foreach (var breakpoint in controller.Breakpoints.Get(path))
            {
                var line = breakpoint.Line - 1;
                if (line < 0 || line >= lines)
                {
                    continue;
                }

                breakpointOfMarker.TryAdd(state.Breakpoints.Add(line).Id, breakpoint.Id);
                state.Decorations.Set(line, KindOf(breakpoint, active));
            }

            if (here is { } place && place.Line >= 1 && place.Line <= lines)
            {
                state.ExecutionLine = place.Line - 1;
            }
        }
        finally
        {
            applying = false;
            knownVersion = state.Document.Version;
        }
    }

    void OnStoreChanged(BreakpointsChange change)
    {
        if (change.Paths.Any(other => SourcePaths.Same(other, path)))
        {
            Interlocked.Increment(ref stamp);
        }
    }

    // A press on the gutter added or removed a marker. A marker that an edit moved is the change handler's business.
    void OnMarkersChanged()
    {
        if (applying || state.Document.Version != knownVersion)
        {
            return;
        }

        var present = state.Breakpoints.All;
        foreach (var marker in present.Where(marker => !breakpointOfMarker.ContainsKey(marker.Id)).ToList())
        {
            breakpointOfMarker[marker.Id] = controller.Breakpoints.Add(path, marker.Line + 1).Id;
        }

        var live = present.Select(static marker => marker.Id).ToHashSet();
        foreach (var (markerId, breakpointId) in breakpointOfMarker.Where(pair => !live.Contains(pair.Key)).ToList())
        {
            breakpointOfMarker.Remove(markerId);
            controller.Breakpoints.Remove(breakpointId);
        }
    }

    // The editor already moved its markers; the store follows, then the markers are drawn from it again so both agree.
    void OnDocumentChanged(DocumentChange change)
    {
        if (change is { FirstLine: 0 } && change.Edits.Count == 0)
        {
            // The text was replaced and the editor clears its markers right after announcing it: draw them next frame.
            shown = (-1, null, false);
            return;
        }

        if (change.LineDelta != 0)
        {
            controller.Breakpoints.Shift(path, change.FirstLine + 2, change.LineDelta);
        }

        Rebuild(shown.Here);
    }

    void OnGutterMenu(int line) => menu.Request(path, line + 1);
}

/// <summary>The editor's hover while a program is stopped: the value of the variable or member chain under the pointer, in front
/// of whatever the language already says.</summary>
/// <param name="controller">Evaluates in the selected frame.</param>
/// <param name="inner">The hover provider of the language, or null.</param>
sealed class DebugHoverProvider(DebugController controller, IHoverProvider? inner) : IHoverProvider
{
    /// <summary>The provider this one answers after.</summary>
    public IHoverProvider? Inner => inner;

    /// <inheritdoc />
    public async Task<HoverInfo?> GetHoverAsync(TextSnapshot snapshot, int offset, CancellationToken cancellation)
    {
        var language = inner is null
            ? null
            : await inner.GetHoverAsync(snapshot, offset, cancellation).ConfigureAwait(false);
        if (!controller.IsStopped)
        {
            return language;
        }

        var (start, end) = ExpressionAt(snapshot.Buffer, offset);
        if (end <= start)
        {
            return language;
        }

        var expression = snapshot.Buffer.GetText(start, end - start);
        if (await controller.EvaluateForHoverAsync(expression, cancellation).ConfigureAwait(false) is not { } evaluated)
        {
            return language;
        }

        var (value, type) = evaluated;
        var shown = $"`{expression}` = `{value}`" + (string.IsNullOrEmpty(type) ? string.Empty : $"  ({type})");
        return new HoverInfo(start, end - start, language is null ? shown : shown + "\n\n" + language.Text);
    }

    /// <summary>The identifier at an offset with the identifiers and dots in front of it, such as <c>order.Total</c>.</summary>
    internal static (int Start, int End) ExpressionAt(ITextBuffer buffer, int offset)
    {
        var (start, end) = TextNavigation.WordAt(buffer, offset);
        if (end <= start)
        {
            return (start, end);
        }

        var line = buffer.LineOf(start);
        var lineStart = buffer.LineStart(line);
        var text = buffer.Line(line);
        var from = start - lineStart;
        while (from >= 2 && text[from - 1] == '.' && IsWordChar(text[from - 2]))
        {
            from -= 2;
            while (from > 0 && IsWordChar(text[from - 1]))
            {
                from--;
            }
        }

        return (lineStart + from, end);
    }

    static bool IsWordChar(char character) => char.IsLetterOrDigit(character) || character == '_';
}
