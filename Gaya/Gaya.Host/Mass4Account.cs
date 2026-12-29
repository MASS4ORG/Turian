namespace Gaya.Host;

/// <summary>The verified identity held in the current Gaya session.</summary>
sealed record Mass4AccountProfile(string Name, string? Email, DateTime ExpiresAt, byte[]? Photo = null);

/// <summary>Owns one window's account state and the lifetime of its browser sign-in attempt.</summary>
sealed class Mass4Account(HttpClient http, Func<string, bool> openBrowser) : IDisposable
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 256 * 1024,
        Timeout = TimeSpan.FromSeconds(20)
    };

    readonly Lock gate = new();
    readonly Func<string, bool> browser = openBrowser;
    readonly Mass4OidcClient client = new(http, openBrowser);
    CancellationTokenSource? attempt;
    Mass4AccountProfile? profile;
    string? error;
    bool disposed;

    internal Mass4Account() : this(Http, ShellOpen.TryOpen)
    {
    }

    internal (Mass4AccountProfile? Profile, bool IsSigningIn, string? Error) Snapshot()
    {
        lock (gate)
        {
            return (profile?.ExpiresAt > DateTime.UtcNow ? profile : null, attempt is not null, error);
        }
    }

    internal void SignIn()
    {
        lock (gate)
        {
            if (disposed || attempt is not null || profile?.ExpiresAt > DateTime.UtcNow)
            {
                return;
            }

            profile = null;
            error = null;
            attempt = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            _ = CompleteSignInAsync(attempt);
        }
    }

    internal void CancelSignIn()
    {
        lock (gate)
        {
            CancelAttempt();
            error = null;
        }
    }

    internal void SignOut()
    {
        lock (gate)
        {
            CancelAttempt();
            profile = null;
            error = null;
        }
    }

    internal void ManageAccount()
    {
        if (!browser(Mass4OidcClient.Authority))
        {
            lock (gate)
            {
                error = L("Could not open the default browser.");
            }
        }
    }

    /// <summary>Cancels any browser sign-in and clears the in-memory session.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            CancelAttempt();
            profile = null;
        }
    }

    async Task CompleteSignInAsync(CancellationTokenSource source)
    {
        Mass4AccountProfile? identity = null;
        string? failure = null;
        try
        {
            identity = await client.SignInAsync(source.Token).ConfigureAwait(false);
        }
        catch (Mass4OidcClient.BrowserUnavailableException)
        {
            failure = L("Could not open the default browser.");
        }
        catch (AccountLoopback.SignInDeclinedException)
        {
            failure = L("MASS4 sign-in was declined.");
        }
        catch (OperationCanceledException)
        {
            failure = L("MASS4 sign-in timed out. Try again.");
        }
        catch (Exception)
        {
            failure = L("MASS4 sign-in failed. Try again.");
        }

        lock (gate)
        {
            if (attempt == source)
            {
                attempt = null;
                profile = identity;
                error = failure;
            }

            source.Dispose();
        }
    }

    void CancelAttempt()
    {
        var source = attempt;
        attempt = null;
        source?.Cancel();
    }
}
