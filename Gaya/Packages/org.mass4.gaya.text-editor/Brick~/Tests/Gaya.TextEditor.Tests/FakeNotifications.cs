using System.Collections.Concurrent;

namespace Gaya.TextEditor.Tests;

/// <summary>Keeps what the user was told.</summary>
sealed class FakeNotifications : INotifications
{
    public ConcurrentQueue<string> Shown { get; } = new();

    public void Show(string message, StatusKind kind = StatusKind.Info) => Shown.Enqueue(message);
}
