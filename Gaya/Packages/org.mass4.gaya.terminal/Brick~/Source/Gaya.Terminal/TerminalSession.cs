using System.Threading.Channels;

namespace Gaya.Terminal;

/// <summary>One running terminal: the program, its pseudoterminal and its screen.</summary>
sealed class TerminalSession : IDisposable
{
    const int ReadSize = 64 * 1024;

    readonly IPseudoTerminal _pty;
    readonly Channel<byte[]> _input = Channel.CreateUnbounded<byte[]>();
    readonly Thread _reader;
    readonly Thread _writer;
    int _framePending;
    int _disposed;
    (int Columns, int Rows, int Width, int Height) _size;

    TerminalSession(TerminalScreen screen, IPseudoTerminal pty, int columns, int rows)
    {
        Screen = screen;
        _pty = pty;
        _size = (columns, rows, 0, 0);

        screen.Output += Send;
        screen.TitleChanged += title => { Title = title; NotifyChanged(always: true); };
        screen.WorkingDirectoryChanged += folder => { WorkingDirectory = folder; NotifyChanged(); };

        _reader = new Thread(Read) { IsBackground = true, Name = "Terminal read" };
        _writer = new Thread(Write) { IsBackground = true, Name = "Terminal write" };
        _reader.Start();
        _writer.Start();
        _ = pty.Exited.ContinueWith(exited =>
        {
            ExitCode = exited.Result;
            NotifyChanged(always: true);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Scrolling, selection, events and input encoding.</summary>
    public TerminalScreen Screen { get; }

    public string Title { get; private set; } = "";

    public string? WorkingDirectory { get; private set; }

    public int ProcessId => _pty.ProcessId;

    public int? ExitCode { get; private set; }

    public bool IsRunning => ExitCode is null;

    /// <summary>There is something new to draw; raised once from any thread until the next snapshot.</summary>
    public event Action? Changed;

    public static TerminalSession Start(
        ProcessLaunch launch, int columns, int rows, int scrollbackLines, TerminalColors colors)
    {
        columns = Math.Max(columns, 2);
        rows = Math.Max(rows, 1);
        var screen = new TerminalScreen(columns, rows, scrollbackLines, colors);
        try
        {
            var pty = PseudoTerminal.Start(launch, columns, rows);
            return new TerminalSession(screen, pty, columns, rows) { WorkingDirectory = launch.WorkingDirectory };
        }
        catch
        {
            screen.Dispose();
            throw;
        }
    }

    public TerminalFrame Snapshot()
    {
        Interlocked.Exchange(ref _framePending, 0);
        return Screen.Snapshot();
    }

    public void SendText(string text) => Send(System.Text.Encoding.UTF8.GetBytes(text));

    public void SendKey(
        TerminalKey key,
        TerminalModifiers modifiers,
        string? text = null,
        TerminalKeyAction action = TerminalKeyAction.Press) =>
        Send(Screen.EncodeKey(key, modifiers, text, action));

    public void Paste(string text) => Send(Screen.EncodePaste(text));

    /// <summary>Queues input for the program without blocking.</summary>
    public void Send(byte[] data)
    {
        if (data.Length > 0)
        {
            _input.Writer.TryWrite(data);
        }
    }

    public void Resize(int columns, int rows, int cellWidthPx, int cellHeightPx)
    {
        var size = (columns, rows, columns * cellWidthPx, rows * cellHeightPx);
        if (_disposed != 0 || columns < 2 || rows < 1 || size == _size)
        {
            return;
        }

        _size = size;
        Screen.Resize(columns, rows, cellWidthPx, cellHeightPx);
        _pty.Resize(columns, rows, columns * cellWidthPx, rows * cellHeightPx);
        NotifyChanged();
    }

    public void Terminate() => _pty.Kill();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _input.Writer.TryComplete();
        _pty.Dispose();

        // A timeout only when a handler on the reader thread waits for the caller; the screen stays safe then.
        _ = _reader.Join(TimeSpan.FromSeconds(2));
        _ = _writer.Join(TimeSpan.FromSeconds(2));
        Screen.Dispose();
    }

    void Read()
    {
        var buffer = new byte[ReadSize];
        try
        {
            int count;
            while ((count = _pty.Output.Read(buffer, 0, buffer.Length)) > 0)
            {
                Screen.Write(buffer.AsSpan(0, count));
                NotifyChanged();
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The pseudoterminal closed under the read.
        }
    }

    void Write()
    {
        var reader = _input.Reader;
        while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (reader.TryRead(out var data))
            {
                _pty.Write(data);
            }
        }
    }

    // Exit and title are raised always: a hidden terminal takes no snapshot, so output alone would mute them.
    void NotifyChanged(bool always = false)
    {
        if (Interlocked.Exchange(ref _framePending, 1) == 0 || always)
        {
            Changed?.Invoke();
        }
    }
}
