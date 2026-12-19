namespace Gaya.Tests;

/// <summary>Shutting the application down releases services that only know asynchronous disposal.</summary>
public sealed class PluginHostDisposalTests
{
    /// <summary>A singleton implementing only <see cref="IAsyncDisposable"/> is disposed without an exception.</summary>
    [Fact]
    public void DisposeReleasesServicesThatAreOnlyAsyncDisposable()
    {
        var service = new AsyncOnlyService();
        var shell = PluginHost.Load([], NullLogger.Instance, services => services.AddSingleton(_ => service));
        Assert.Same(service, shell.Services.GetRequiredService<AsyncOnlyService>());

        shell.Dispose();

        Assert.True(service.Disposed);
    }

    sealed class AsyncOnlyService : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
