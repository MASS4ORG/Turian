using System.ComponentModel;
using System.Runtime.Versioning;

namespace Gaya.Terminal;

/// <summary>A pseudoterminal on Linux and macOS, with the child spawned as the leader of its own session.</summary>
[UnsupportedOSPlatform("windows")]
sealed unsafe class UnixPseudoTerminal : IPseudoTerminal
{
    const int SighUp = 1;
    const int SigKill = 9;
    const short PollIn = 1;
    const short PollOut = 4;
    const int ErrorInterrupted = 4;
    const int PollMs = 100;
    static readonly TimeSpan Grace = TimeSpan.FromMilliseconds(300);
    static readonly Lock NameGate = new();

    readonly int _master;
    readonly Lock _readGate = new();
    readonly Lock _writeGate = new();
    readonly Lock _closeGate = new();
    readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _closed;
    int _slave;

    UnixPseudoTerminal(int master, int process, int heldSlave)
    {
        _master = master;
        _slave = heldSlave;
        ProcessId = process;
        Output = new OutputStream(this);
        new Thread(Reap) { IsBackground = true, Name = "Terminal wait" }.Start();
    }

    public Stream Output { get; }

    public int ProcessId { get; }

    public Task<int> Exited => _exited.Task;

    public static UnixPseudoTerminal Start(
        ProcessLaunch launch, SortedDictionary<string, string> environment, int columns, int rows)
    {
        var mac = OperatingSystem.IsMacOS();
        const int readWrite = 2;
        var noControllingTty = mac ? 0x20000 : 0x100;
        var closeOnExec = mac ? 0 : 0x80000;

        var master = UnixNative.posix_openpt(readWrite | noControllingTty | closeOnExec);
        if (master < 0)
        {
            throw Failure(launch, Marshal.GetLastPInvokeError());
        }

        try
        {
            if (UnixNative.grantpt(master) != 0 || UnixNative.unlockpt(master) != 0)
            {
                throw Failure(launch, Marshal.GetLastPInvokeError());
            }

            // macOS posix_openpt takes no close-on-exec flag (FIOCLEX); both need reads that never block (FIONBIO).
            var nonBlocking = 1;
            if (mac)
            {
                _ = UnixNative.Ioctl(master, 0x20006601, null);
            }

            _ = UnixNative.Ioctl(master, mac ? 0x8004667eu : 0x5421u, &nonBlocking);

            // macOS drops a size set while nothing holds the slave, so hold it open until the child has its own.
            var name = SlaveName(master);
            var slave = UnixNative.open(name, readWrite | noControllingTty | (mac ? 0x1000000 : closeOnExec));
            if (slave < 0)
            {
                throw Failure(launch, Marshal.GetLastPInvokeError());
            }

            // macOS drops unread output when the last slave descriptor closes, so keep this one until it is read.
            var held = false;
            try
            {
                Resize(master, columns, rows, 0, 0);
                var process = Spawn(launch, environment, name, readWrite);
                held = mac;
                return new UnixPseudoTerminal(master, process, held ? slave : -1);
            }
            finally
            {
                if (!held)
                {
                    _ = UnixNative.close(slave);
                }
            }
        }
        catch
        {
            _ = UnixNative.close(master);
            throw;
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        lock (_writeGate)
        {
            fixed (byte* start = data)
            {
                var sent = 0;
                while (sent < data.Length && !_closed)
                {
                    var written = UnixNative.write(_master, start + sent, (nuint)(data.Length - sent));
                    if (written > 0)
                    {
                        sent += (int)written;
                    }
                    else if (!Wait(PollOut))
                    {
                        return;
                    }
                }
            }
        }
    }

    public void Resize(int columns, int rows, int widthPx, int heightPx)
    {
        lock (_closeGate)
        {
            if (!_closed)
            {
                Resize(_master, columns, rows, widthPx, heightPx);
            }
        }
    }

    public void Kill()
    {
        // Once reaped, the process id may belong to someone else.
        if (_exited.Task.IsCompleted)
        {
            return;
        }

        _ = UnixNative.kill(-ProcessId, SighUp);
        if (_exited.Task.Wait(Grace))
        {
            return;
        }

        _ = UnixNative.kill(-ProcessId, SigKill);
    }

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        Kill();
        _ = _exited.Task.Wait(TimeSpan.FromSeconds(2));
        _closed = true;
        lock (_readGate)
            lock (_writeGate)
                lock (_closeGate)
                {
                    // The master first: closing the slave before it would wait for the output to be read.
                    _ = UnixNative.close(_master);
                    ReleaseSlave();
                }
    }

    void ReleaseSlave()
    {
        if (_slave >= 0)
        {
            _ = UnixNative.close(_slave);
            _slave = -1;
        }
    }

    static InvalidOperationException Failure(ProcessLaunch launch, int error) =>
        new($"Could not start '{launch.FileName}': {new Win32Exception(error).Message}");

    static void Resize(int master, int columns, int rows, int widthPx, int heightPx)
    {
        var size = new UnixNative.WindowSize
        {
            Rows = (ushort)rows,
            Columns = (ushort)columns,
            WidthPx = (ushort)Math.Clamp(widthPx, 0, ushort.MaxValue),
            HeightPx = (ushort)Math.Clamp(heightPx, 0, ushort.MaxValue),
        };
        _ = UnixNative.Ioctl(master, OperatingSystem.IsMacOS() ? 0x80087467u : 0x5414u, &size);
    }

    static string SlaveName(int master)
    {
        if (OperatingSystem.IsMacOS())
        {
            lock (NameGate)
            {
                return Marshal.PtrToStringUTF8(UnixNative.ptsname(master))!;
            }
        }

        var buffer = stackalloc byte[256];
        var error = UnixNative.ptsname_r(master, buffer, 256);
        return error == 0 ? Marshal.PtrToStringUTF8((IntPtr)buffer)! : throw new Win32Exception(error);
    }

    static int Spawn(
        ProcessLaunch launch, SortedDictionary<string, string> environment, string slave, int readWrite)
    {
        const int setSigDefault = 0x04;
        const int setSigMask = 0x08;
        var setSession = OperatingSystem.IsMacOS() ? 0x400 : 0x80;
        var closeByDefault = OperatingSystem.IsMacOS() ? 0x4000 : 0;

        // Both types are opaque and at most a few hundred bytes; a sigset_t is at most 128.
        var actions = NativeMemory.AllocZeroed(1024);
        var attributes = NativeMemory.AllocZeroed(1024);
        var signals = NativeMemory.AllocZeroed(128);
        var arguments = Strings([launch.FileName, .. launch.Arguments]);
        var variables = Strings([.. environment.Select(static pair => $"{pair.Key}={pair.Value}")]);
        try
        {
            _ = UnixNative.posix_spawn_file_actions_init(actions);
            _ = UnixNative.posix_spawnattr_init(attributes);
            _ = UnixNative.sigfillset(signals);
            _ = UnixNative.posix_spawnattr_setsigdefault(attributes, signals);
            _ = UnixNative.sigemptyset(signals);
            _ = UnixNative.posix_spawnattr_setsigmask(attributes, signals);
            _ = UnixNative.posix_spawnattr_setflags(
                attributes, (short)(setSigDefault | setSigMask | setSession | closeByDefault));

            if (launch.WorkingDirectory is { Length: > 0 } folder)
            {
                _ = UnixNative.posix_spawn_file_actions_addchdir_np(actions, folder);
            }

            // A session leader's first open of a terminal without O_NOCTTY makes it the controlling one.
            _ = UnixNative.posix_spawn_file_actions_addopen(actions, 0, slave, readWrite, 0);
            _ = UnixNative.posix_spawn_file_actions_adddup2(actions, 0, 1);
            _ = UnixNative.posix_spawn_file_actions_adddup2(actions, 0, 2);

            var process = 0;
            var error = UnixNative.posix_spawnp(&process, launch.FileName, actions, attributes, arguments, variables);
            return error == 0 ? process : throw Failure(launch, error);
        }
        finally
        {
            _ = UnixNative.posix_spawn_file_actions_destroy(actions);
            _ = UnixNative.posix_spawnattr_destroy(attributes);
            NativeMemory.Free(actions);
            NativeMemory.Free(attributes);
            NativeMemory.Free(signals);
            Free(arguments);
            Free(variables);
        }
    }

    /// <summary>A null terminated array of UTF-8 strings.</summary>
    static byte** Strings(IReadOnlyList<string> values)
    {
        var array = (byte**)NativeMemory.AllocZeroed((nuint)(values.Count + 1), (nuint)sizeof(byte*));
        for (var i = 0; i < values.Count; i++)
        {
            array[i] = (byte*)Marshal.StringToCoTaskMemUTF8(values[i]);
        }

        return array;
    }

    static void Free(byte** array)
    {
        for (var i = 0; array[i] != null; i++)
        {
            Marshal.FreeCoTaskMem((IntPtr)array[i]);
        }

        NativeMemory.Free(array);
    }

    void Reap()
    {
        var status = 0;
        int result;
        do
        {
            result = UnixNative.waitpid(ProcessId, &status, 0);
        }
        while (result < 0 && Marshal.GetLastPInvokeError() == ErrorInterrupted);

        var signal = status & 0x7f;
        _exited.TrySetResult(result < 0 ? -1 : signal == 0 ? (status >> 8) & 0xff : 128 + signal);
    }

    /// <summary>Blocks until the master is ready or the terminal closes; false means closed or failed.</summary>
    bool Wait(short events)
    {
        var descriptor = new UnixNative.PollDescriptor { Descriptor = _master, Events = events };

        // shortcut: wakes ten times a second to see Dispose; add a wake pipe if idle terminals show up in profiles.
        while (!_closed)
        {
            var ready = UnixNative.poll(&descriptor, 1, PollMs);
            if (ready > 0)
            {
                return true;
            }

            if (ready < 0 && Marshal.GetLastPInvokeError() != ErrorInterrupted)
            {
                return false;
            }

            // The program ended and all it wrote is read: let go of the slave so the read can end.
            if (ready == 0 && events == PollIn && _exited.Task.IsCompleted)
            {
                ReleaseSlave();
            }
        }

        return false;
    }

    // Whether to read again after a read that gave nothing; EIO means every descriptor of the slave is closed.
    bool WaitForMore(int error) =>
        (error == ErrorInterrupted || error == (OperatingSystem.IsMacOS() ? 35 : 11)) && Wait(PollIn);

    int Read(Span<byte> target)
    {
        lock (_readGate)
        {
            var total = 0;
            fixed (byte* start = target)
            {
                while (!_closed && total < target.Length)
                {
                    var count = UnixNative.read(_master, start + total, (nuint)(target.Length - total));
                    if (count > 0)
                    {
                        total += (int)count;
                        continue;
                    }

                    // Return what is already here.
                    var error = count < 0 ? Marshal.GetLastPInvokeError() : 0;
                    if (total > 0 || !WaitForMore(error))
                    {
                        break;
                    }
                }
            }

            return total;
        }
    }

    sealed class OutputStream(UnixPseudoTerminal owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => owner.Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) => owner.Read(buffer);

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
