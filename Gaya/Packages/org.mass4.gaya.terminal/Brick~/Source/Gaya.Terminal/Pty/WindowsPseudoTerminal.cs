using System.ComponentModel;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Gaya.Terminal;

/// <summary>A ConPTY pseudoconsole, with the child and its descendants held in a job object.</summary>
[SupportedOSPlatform("windows")]
sealed unsafe class WindowsPseudoTerminal : IPseudoTerminal
{
    readonly Lock _gate = new();
    readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly FileStream _input;
    readonly IntPtr _process;
    readonly IntPtr _job;
    IntPtr _console;
    bool _disposed;

    WindowsPseudoTerminal(
        IntPtr console, IntPtr job, WindowsNative.ProcessInformation information, SafeFileHandle input,
        SafeFileHandle output)
    {
        _console = console;
        _job = job;
        _process = information.Process;
        ProcessId = information.ProcessId;
        _input = new FileStream(input, FileAccess.Write, 0);
        Output = new FileStream(output, FileAccess.Read, 0);
        new Thread(Watch) { IsBackground = true, Name = "Terminal wait" }.Start();
    }

    public Stream Output { get; }

    public int ProcessId { get; }

    public Task<int> Exited => _exited.Task;

    public static WindowsPseudoTerminal Start(
        ProcessLaunch launch, SortedDictionary<string, string> environment, int columns, int rows)
    {
        if (!WindowsNative.CreatePipe(out var inputRead, out var inputWrite, IntPtr.Zero, 0))
        {
            throw Failure(launch, Marshal.GetLastPInvokeError());
        }

        if (!WindowsNative.CreatePipe(out var outputRead, out var outputWrite, IntPtr.Zero, 0))
        {
            inputRead.Dispose();
            inputWrite.Dispose();
            throw Failure(launch, Marshal.GetLastPInvokeError());
        }

        var console = IntPtr.Zero;
        var job = IntPtr.Zero;
        try
        {
            var size = new WindowsNative.Coordinate { X = (short)columns, Y = (short)rows };
            var result = WindowsNative.CreatePseudoConsole(size, inputRead, outputWrite, 0, out console);
            if (result != 0)
            {
                throw Failure(launch, result);
            }

            job = CreateJob(launch);
            var information = CreateProcess(launch, environment, console, job);
            return new WindowsPseudoTerminal(console, job, information, inputWrite, outputRead);
        }
        catch
        {
            inputWrite.Dispose();
            outputRead.Dispose();
            if (console != IntPtr.Zero)
            {
                WindowsNative.ClosePseudoConsole(console);
            }

            if (job != IntPtr.Zero)
            {
                _ = WindowsNative.CloseHandle(job);
            }

            throw;
        }
        finally
        {
            // The pseudoconsole holds its own duplicates; keeping these would stop the output from ever ending.
            inputRead.Dispose();
            outputWrite.Dispose();
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        try
        {
            _input.Write(data);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The program is gone and nothing can read the input.
        }
    }

    public void Resize(int columns, int rows, int widthPx, int heightPx)
    {
        lock (_gate)
        {
            if (_console == IntPtr.Zero)
            {
                return;
            }

            var size = new WindowsNative.Coordinate { X = (short)columns, Y = (short)rows };
            _ = WindowsNative.ResizePseudoConsole(_console, size);
        }
    }

    public void Kill()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _ = WindowsNative.TerminateJobObject(_job, 1);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Kill();

        // The waiter closes the pseudoconsole, which needs the output still being read.
        _ = _exited.Task.Wait(TimeSpan.FromSeconds(2));
        lock (_gate)
        {
            _disposed = true;
            _ = WindowsNative.CloseHandle(_job);
        }

        _input.Dispose();
        Output.Dispose();
    }

    static InvalidOperationException Failure(ProcessLaunch launch, int error) =>
        new($"Could not start '{launch.FileName}': {new Win32Exception(error).Message}");

    static IntPtr CreateJob(ProcessLaunch launch)
    {
        var job = WindowsNative.CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        if (job == IntPtr.Zero)
        {
            throw Failure(launch, Marshal.GetLastPInvokeError());
        }

        var limits = stackalloc byte[WindowsNative.ExtendedLimitSize];
        new Span<byte>(limits, WindowsNative.ExtendedLimitSize).Clear();
        *(uint*)(limits + WindowsNative.LimitFlagsOffset) = WindowsNative.KillOnJobClose;
        if (WindowsNative.SetInformationJobObject(
                job, WindowsNative.ExtendedLimitInformation, limits, WindowsNative.ExtendedLimitSize))
        {
            return job;
        }

        var error = Marshal.GetLastPInvokeError();
        _ = WindowsNative.CloseHandle(job);
        throw Failure(launch, error);
    }

    static WindowsNative.ProcessInformation CreateProcess(
        ProcessLaunch launch, SortedDictionary<string, string> environment, IntPtr console, IntPtr job)
    {
        nuint listSize = 0;
        _ = WindowsNative.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref listSize);
        var list = Marshal.AllocHGlobal((nint)listSize);
        var initialized = false;
        try
        {
            initialized = WindowsNative.InitializeProcThreadAttributeList(list, 1, 0, ref listSize);
            if (!initialized || !WindowsNative.UpdateProcThreadAttribute(list, 0,
                    WindowsNative.PseudoConsoleAttribute, console, (nuint)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                throw Failure(launch, Marshal.GetLastPInvokeError());
            }

            return Create(launch, environment, list, job);
        }
        finally
        {
            if (initialized)
            {
                WindowsNative.DeleteProcThreadAttributeList(list);
            }

            Marshal.FreeHGlobal(list);
        }
    }

    static WindowsNative.ProcessInformation Create(
        ProcessLaunch launch, SortedDictionary<string, string> environment, IntPtr list, IntPtr job)
    {
        // Null standard handles keep a redirected studio from handing the child its own.
        var startup = new WindowsNative.StartupInfo
        {
            Size = sizeof(WindowsNative.StartupInfo),
            Flags = WindowsNative.StartUseStdHandles,
            AttributeList = list,
        };
        var command = (PseudoTerminal.CommandLine(launch) + '\0').ToCharArray();
        var block = Block(environment);
        var folder = launch.WorkingDirectory is { Length: > 0 } directory ? directory : null;

        fixed (char* commandPointer = command)
        fixed (char* blockPointer = block)
        {
            if (!WindowsNative.CreateProcessW(null, commandPointer, IntPtr.Zero, IntPtr.Zero, false,
                    WindowsNative.ExtendedStartupInfo | WindowsNative.UnicodeEnvironment
                    | WindowsNative.CreateSuspended, blockPointer, folder, &startup, out var information))
            {
                throw Failure(launch, Marshal.GetLastPInvokeError());
            }

            Contain(launch, information, job);
            return information;
        }
    }

    // Each variable ends with a null, and so does the list.
    static char[] Block(SortedDictionary<string, string> environment) =>
        (string.Concat(environment.Select(static pair => $"{pair.Key}={pair.Value}\0")) + '\0').ToCharArray();

    // The child starts suspended until it is in the job, so that no descendant escapes it.
    static void Contain(ProcessLaunch launch, WindowsNative.ProcessInformation information, IntPtr job)
    {
        if (!WindowsNative.AssignProcessToJobObject(job, information.Process))
        {
            var error = Marshal.GetLastPInvokeError();
            _ = WindowsNative.TerminateProcess(information.Process, 1);
            _ = WindowsNative.CloseHandle(information.Thread);
            _ = WindowsNative.CloseHandle(information.Process);
            throw Failure(launch, error);
        }

        _ = WindowsNative.ResumeThread(information.Thread);
        _ = WindowsNative.CloseHandle(information.Thread);
    }

    void Watch()
    {
        _ = WindowsNative.WaitForSingleObject(_process, WindowsNative.Infinite);
        var code = WindowsNative.GetExitCodeProcess(_process, out var exit) ? exit : -1;
        _ = WindowsNative.CloseHandle(_process);

        IntPtr console;
        lock (_gate)
        {
            console = _console;
            _console = IntPtr.Zero;
        }

        // Ends the output pipe; older systems block here until it is drained.
        if (console != IntPtr.Zero)
        {
            WindowsNative.ClosePseudoConsole(console);
        }

        _exited.TrySetResult(code);
    }
}
