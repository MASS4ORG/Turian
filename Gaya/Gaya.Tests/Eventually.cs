namespace Gaya.Tests;

/// <summary>Waits for work that finishes on another thread.</summary>
static class Eventually
{
    /// <summary>Polls until <paramref name="condition"/> holds; fails the test after 20 seconds.</summary>
    /// <param name="condition">What to wait for.</param>
    public static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
