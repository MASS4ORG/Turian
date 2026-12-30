using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Gaya.Host;

/// <summary>Signs in with the system browser and verifies the identity issued to Gaya.</summary>
sealed class Mass4OidcClient(HttpClient http, Func<string, bool> openBrowser)
{
    internal const string Authority = "https://account.mass4.org/";
    internal const string ClientId = "gaya-desktop";
    static readonly Uri Origin = new(Authority);
    static readonly JsonWebTokenHandler Tokens = new();

    internal async Task<Mass4AccountProfile> SignInAsync(CancellationToken cancellationToken)
    {
        var discovery = await http.GetStringAsync(
            new Uri(Origin, ".well-known/openid-configuration"), cancellationToken).ConfigureAwait(false);
        var configuration = OpenIdConnectConfiguration.Create(discovery);
        if (configuration.Issuer != Authority)
        {
            throw new InvalidDataException("The account service returned an unexpected issuer.");
        }

        var authorizationEndpoint = Endpoint(configuration.AuthorizationEndpoint);
        var tokenEndpoint = Endpoint(configuration.TokenEndpoint);
        var keysEndpoint = Endpoint(configuration.JwksUri);
        var state = RandomValue();
        var nonce = RandomValue();
        var verifier = RandomValue();
        var (code, redirect) = await AuthorizeAsync(authorizationEndpoint, state, nonce, verifier, cancellationToken)
            .ConfigureAwait(false);
        var token = await ExchangeAsync(tokenEndpoint, code, redirect, verifier, cancellationToken)
            .ConfigureAwait(false);
        var keys = await http.GetStringAsync(keysEndpoint, cancellationToken).ConfigureAwait(false);
        return await ReadAccountAsync(token, keys, nonce, cancellationToken).ConfigureAwait(false);
    }

    async Task<(string Code, string Redirect)> AuthorizeAsync(Uri endpoint, string state, string nonce, string verifier,
        CancellationToken cancellationToken)
    {
        using var callback = new AccountLoopback();
        var redirect = callback.RedirectUri.AbsoluteUri;
        var query = new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["redirect_uri"] = redirect,
            ["response_type"] = "code",
            ["response_mode"] = "query",
            ["scope"] = "openid profile email",
            ["state"] = state,
            ["nonce"] = nonce,
            ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        };
        var authorization = new UriBuilder(endpoint)
        {
            Query = string.Join('&', query.Select(static item => item.Key + "=" + Uri.EscapeDataString(item.Value)))
        };
        cancellationToken.ThrowIfCancellationRequested();
        if (!openBrowser(authorization.Uri.AbsoluteUri))
        {
            throw new BrowserUnavailableException();
        }

        var code = await callback.WaitForCodeAsync(state, cancellationToken).ConfigureAwait(false);
        return (code, redirect);
    }

    async Task<string> ExchangeAsync(Uri endpoint, string code, string redirect, string verifier,
        CancellationToken cancellationToken)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = redirect,
            ["code_verifier"] = verifier
        });
        using var response = await http.PostAsync(endpoint, form, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var message = new OpenIdConnectMessage(json);
        return string.IsNullOrEmpty(message.IdToken)
            ? throw new InvalidDataException("The account service did not return an identity token.")
            : message.IdToken;
    }

    async Task<Mass4AccountProfile> ReadAccountAsync(string token, string keys, string nonce,
        CancellationToken cancellationToken)
    {
        var validation = new TokenValidationParameters
        {
            IssuerSigningKeys = JsonWebKeySet.Create(keys).GetSigningKeys(),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidIssuer = Authority,
            ValidAudience = ClientId,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateIssuerSigningKey = true,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
        var result = await Tokens.ValidateTokenAsync(token, validation).ConfigureAwait(false);
        if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt)
        {
            throw new InvalidDataException("The account service returned an invalid identity token.");
        }

        var profile = ReadProfile(jwt, nonce);
        var photo = await LoadPhotoAsync(jwt.Subject, cancellationToken).ConfigureAwait(false);
        return profile with { Photo = photo };
    }

    internal async Task<byte[]?> LoadPhotoAsync(string subject, CancellationToken cancellationToken)
    {
        if (subject is "." or "..")
        {
            return null;
        }

        // MASS4 keys a 256 px WebP by account ID and redirects to a short-lived ticket URL on its media host.
        var url = new Uri(Origin, "photos/" + Uri.EscapeDataString(subject));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return await DownloadPhotoAsync(url, followRedirect: true, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    async Task<byte[]?> DownloadPhotoAsync(Uri url, bool followRedirect, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        // The client never redirects by itself (the token exchange must not), so the photo's one hop is followed here.
        if (followRedirect && (int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
        {
            var target = new Uri(url, location);
            return target.Scheme == Uri.UriSchemeHttps
                ? await DownloadPhotoAsync(target, followRedirect: false, cancellationToken).ConfigureAwait(false)
                : null;
        }

        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "image/webp")
        {
            return null;
        }

        await response.Content.LoadIntoBufferAsync(256 * 1024, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
    }

    static Mass4AccountProfile ReadProfile(JsonWebToken jwt, string nonce)
    {
        if (!ClaimsMatch(jwt, nonce) || jwt.ValidTo <= DateTime.UtcNow)
        {
            throw new InvalidDataException("The account service returned an invalid identity token.");
        }

        jwt.TryGetPayloadValue<string>("email", out var email);
        jwt.TryGetPayloadValue<string>("name", out var name);
        return new Mass4AccountProfile(jwt.Subject, string.IsNullOrWhiteSpace(name) ? email ?? "MASS4" : name, email);
    }

    static bool ClaimsMatch(JsonWebToken jwt, string nonce) =>
        jwt.Audiences.SequenceEqual([ClientId])
        && (!jwt.TryGetPayloadValue<string>("azp", out var party) || party == ClientId)
        && jwt.TryGetPayloadValue<string>("nonce", out var tokenNonce) && tokenNonce == nonce
        && !string.IsNullOrWhiteSpace(jwt.Subject) && jwt.IssuedAt != DateTime.MinValue;

    static Uri Endpoint(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var endpoint)
        && endpoint.Scheme == Origin.Scheme && endpoint.IdnHost == Origin.IdnHost && endpoint.Port == Origin.Port
        && endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0
            ? endpoint
            : throw new InvalidDataException("The account service returned an unexpected endpoint.");

    static string RandomValue() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    internal sealed class BrowserUnavailableException : Exception;
}
