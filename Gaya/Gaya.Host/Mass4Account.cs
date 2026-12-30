using System.Text.Json.Serialization;

namespace Gaya.Host;

/// <summary>The verified identity Gaya shows; it is remembered between runs and holds no credential.</summary>
sealed record Mass4AccountProfile(string Subject, string Name, string? Email,
    [property: JsonIgnore] byte[]? Photo = null);

/// <summary>Owns one window's account state and the lifetime of its browser sign-in attempt.</summary>
sealed class Mass4Account : IDisposable
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        MaxResponseContentBufferSize = 256 * 1024,
        Timeout = TimeSpan.FromSeconds(20)
    };

    readonly Lock gate = new();
    readonly Func<string, bool> browser;
    readonly Mass4OidcClient client;
    readonly string sessionPath;
    CancellationTokenSource? attempt;
    Mass4AccountProfile? profile;
    string? error;
    bool disposed;
    bool loadingPhoto;

    internal Mass4Account() : this(Http, ShellOpen.TryOpen, UserConfigPath.For("account.json"))
    {
    }

    internal Mass4Account(HttpClient http, Func<string, bool> openBrowser, string sessionPath)
    {
        browser = openBrowser;
        client = new Mass4OidcClient(http, openBrowser);
        this.sessionPath = sessionPath;
        if (Recall() is { } restored)
        {
            profile = restored;
            loadingPhoto = true;
            _ = Task.Run(() => RestorePhotoAsync(restored));
        }
    }

    /// <summary>Whether a remembered account's photo is still on its way, so the view should keep drawing.</summary>
    internal bool IsLoadingPhoto
    {
        get
        {
            lock (gate)
            {
                return loadingPhoto;
            }
        }
    }

    internal (Mass4AccountProfile? Profile, bool IsSigningIn, string? Error) Snapshot()
    {
        lock (gate)
        {
            return (profile, attempt is not null, error);
        }
    }

    internal void SignIn()
    {
        lock (gate)
        {
            if (disposed || attempt is not null || profile is not null)
            {
                return;
            }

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
            Forget();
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

    /// <summary>Cancels any browser sign-in and clears the in-memory session; the remembered identity stays.</summary>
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
                if (identity is not null)
                {
                    Remember(identity);
                }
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

    // shortcut: remembers who signed in, not a credential; request refresh tokens once Gaya calls MASS4 services
    // for the user.
    Mass4AccountProfile? Recall()
    {
        try
        {
            return JsonSerializer.Deserialize<Mass4AccountProfile>(File.ReadAllText(sessionPath)) is { } saved
                && !string.IsNullOrWhiteSpace(saved.Subject) && !string.IsNullOrWhiteSpace(saved.Name)
                    ? saved
                    : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    void Remember(Mass4AccountProfile identity)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(sessionPath))!);
            using var stream = new FileStream(sessionPath, options);
            JsonSerializer.Serialize(stream, identity);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The user stays signed in for this run.
        }
    }

    void Forget()
    {
        try
        {
            File.Delete(sessionPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing to delete, or the file is out of reach; this run is signed out either way.
        }
    }

    async Task RestorePhotoAsync(Mass4AccountProfile restored)
    {
        byte[]? photo = null;
        try
        {
            photo = await client.LoadPhotoAsync(restored.Subject, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            lock (gate)
            {
                // Signing out, signing in or closing the window meanwhile wins.
                if (photo is not null && ReferenceEquals(profile, restored))
                {
                    profile = restored with { Photo = photo };
                }

                loadingPhoto = false;
            }
        }
    }
}
