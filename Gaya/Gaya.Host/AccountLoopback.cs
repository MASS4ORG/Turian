using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;

namespace Gaya.Host;

/// <summary>Receives a browser authorization response on an ephemeral IPv4 loopback port.</summary>
sealed class AccountLoopback : IDisposable
{
    internal const string CallbackPath = "/gaya/auth/callback";
    const int MaxHeaderBytes = 16 * 1024;
    readonly TcpListener listener = new(IPAddress.Loopback, 0);

    internal AccountLoopback()
    {
        listener.Start();
        RedirectUri = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{CallbackPath}");
    }

    internal Uri RedirectUri { get; }

    internal async Task<string> WaitForCodeAsync(string state, CancellationToken cancellationToken)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var token = timeout.Token;
            var stream = client.GetStream();
            try
            {
                var target = await ReadTargetAsync(stream, token).ConfigureAwait(false);
                if (target is not null && TryReadCallback(target, state, out var code))
                {
                    await ReplyAsync(stream, code is not null, token).ConfigureAwait(false);
                    return code ?? throw new SignInDeclinedException();
                }

                await ReplyAsync(stream, false, token, validCallback: false).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A stalled local connection must not hold the listener open.
            }
            catch (IOException)
            {
                // An interrupted connection cannot complete the callback.
            }
        }
    }

    /// <summary>Closes the callback port.</summary>
    public void Dispose() => listener.Stop();

    static async Task<string?> ReadTargetAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxHeaderBytes];
        var used = 0;
        while (used < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(used), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            var searchFrom = Math.Max(0, used - 3);
            used += read;
            var headersEnd = buffer.AsSpan(searchFrom, used - searchFrom).IndexOf("\r\n\r\n"u8);
            if (headersEnd >= 0)
            {
                return RequestTarget(buffer.AsSpan(0, searchFrom + headersEnd + 2));
            }
        }

        return null;
    }

    static string? RequestTarget(ReadOnlySpan<byte> headers)
    {
        var lineEnd = headers.IndexOf("\r\n"u8);
        var parts = Encoding.ASCII.GetString(headers[..lineEnd]).Split(' ');
        return parts.Length == 3 && parts[0] == "GET" && parts[2] is "HTTP/1.0" or "HTTP/1.1" ? parts[1] : null;
    }

    static bool TryReadCallback(string target, string state, out string? code)
    {
        code = null;
        var queryStart = target.IndexOf('?');
        if (queryStart < 0 || target[..queryStart] != CallbackPath || target.Contains('#'))
        {
            return false;
        }

        var query = HttpUtility.ParseQueryString(target[(queryStart + 1)..]);
        if (SingleValue(query.GetValues("state")) != state)
        {
            return false;
        }

        if (query.GetValues("error") is null)
        {
            code = SingleValue(query.GetValues("code"));
        }

        return true;
    }

    static string? SingleValue(string[]? values) => values is [{ Length: > 0 } value] ? value : null;

    static string CallbackPage(bool received)
    {
        var title = received ? "Return to Gaya" : "Sign-in needs attention";
        var instruction = received ? "You can close this tab. Gaya will finish signing in."
            : "Close this tab, return to Gaya, and try signing in again.";
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{{title}}</title>
              <style>
                :root {
                  color-scheme: light dark;
                  font-family: system-ui, sans-serif;
                  background: #f4f6fb;
                  color: #172033;
                }
                * { box-sizing: border-box; }
                body { min-height: 100vh; margin: 0; padding: 24px; display: grid; place-items: center; }
                main {
                  width: min(100%, 480px);
                  padding: clamp(24px, 7vw, 40px);
                  border: 1px solid #dfe4ee;
                  border-radius: 16px;
                  background: #fff;
                  box-shadow: 0 16px 48px #17203314;
                }
                .brand { margin: 0 0 24px; color: #5746b8; font-weight: 700; }
                h1 { margin: 0 0 12px; font-size: 1.55rem; }
                p { margin: 0; color: #515d70; line-height: 1.6; }
                @media (prefers-color-scheme: dark) {
                  :root { background: #10131b; color: #f3f4f8; }
                  main { background: #191e29; border-color: #2b3342; box-shadow: 0 16px 48px #0005; }
                  .brand { color: #c3baff; }
                  p { color: #b2bbca; }
                }
              </style>
            </head>
            <body>
              <main>
                <p class="brand">Gaya</p>
                <h1>{{title}}</h1>
                <p>{{instruction}}</p>
              </main>
            </body>
            </html>
            """;
    }

    static ValueTask ReplyAsync(NetworkStream stream, bool received, CancellationToken cancellationToken,
        bool validCallback = true)
    {
        var status = validCallback ? "200 OK" : "400 Bad Request";
        var bodyBytes = Encoding.UTF8.GetBytes(CallbackPage(received));
        var headers = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\n" +
                      "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                      "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; " +
                      "form-action 'none'; frame-ancestors 'none'\r\nConnection: close\r\n" +
                      $"Content-Length: {bodyBytes.Length}\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(headers);
        var response = new byte[headerBytes.Length + bodyBytes.Length];
        headerBytes.CopyTo(response, 0);
        bodyBytes.CopyTo(response, headerBytes.Length);
        return stream.WriteAsync(response, cancellationToken);
    }

    internal sealed class SignInDeclinedException : Exception;
}
