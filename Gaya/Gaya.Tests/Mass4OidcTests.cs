using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Web;

namespace Gaya.Tests;

/// <summary>Verifies the desktop sign-in through a loopback callback and signed identity.</summary>
public sealed class Mass4OidcTests
{
    /// <summary>Only a verified identity can load the optional MASS4 profile photo.</summary>
    [Theory]
    [InlineData(true, true, "photo")]
    [InlineData(true, true, "missing")]
    [InlineData(true, true, "invalid")]
    [InlineData(true, true, "unavailable")]
    [InlineData(false, true, "photo")]
    [InlineData(true, false, "photo")]
    public async Task VerifiesStatePkceAndIdentity(bool correctNonce, bool correctSignature, string photo)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var cancellationToken = deadline.Token;
        using var provider = new AccountProvider(correctNonce, correctSignature, photo);
        using var http = new HttpClient(provider);
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        var launched = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var account = new Mass4Account(http, url => launched.TrySetResult(new Uri(url)));
        account.SignIn();
        var authorization = await launched.Task.WaitAsync(cancellationToken);
        var parameters = HttpUtility.ParseQueryString(authorization.Query);
        Assert.Equal("openid profile email", parameters["scope"]);
        Assert.Equal("S256", parameters["code_challenge_method"]);
        provider.Nonce = parameters["nonce"];
        provider.Challenge = parameters["code_challenge"];
        var redirect = new Uri(parameters["redirect_uri"]!);
        Assert.Equal("127.0.0.1", redirect.Host);
        Assert.Equal(AccountLoopback.CallbackPath, redirect.AbsolutePath);
        Assert.False(redirect.IsDefaultPort);
        provider.Redirect = redirect.AbsoluteUri;

        using var wrongState = await browser.GetAsync(new Uri(redirect, "?state=unexpected&code=discard"),
            cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, wrongState.StatusCode);
        await VerifyCallbackPageAsync(wrongState, "try signing in again", "discard", cancellationToken);
        Assert.True(account.Snapshot().IsSigningIn);
        using var accepted = await browser.GetAsync(new Uri(redirect, $"?state={parameters["state"]}&code=accepted"),
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        await VerifyCallbackPageAsync(accepted, "You can close this tab", parameters["state"]!, cancellationToken);
        await Eventually.Until(() => !account.Snapshot().IsSigningIn);
        var (profile, _, error) = account.Snapshot();
        if (correctNonce && correctSignature)
        {
            Assert.Null(error);
            var identity = Assert.IsType<Mass4AccountProfile>(profile);
            Assert.Equal("Example Person", identity.Name);
            Assert.Equal("person@example.test", identity.Email);
            Assert.Equal(provider.Photo, identity.Photo);
            Assert.Equal(1, provider.PhotoRequests);
            VerifyAvatar(identity.Photo, photo == "photo");
        }
        else
        {
            Assert.Null(profile);
            Assert.NotNull(error);
            Assert.Equal(0, provider.PhotoRequests);
        }

        VerifyAccountMenu(account, correctNonce && correctSignature);
    }

    static async Task VerifyCallbackPageAsync(HttpResponseMessage response, string message, string callbackValue,
        CancellationToken cancellationToken)
    {
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var page = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("prefers-color-scheme: dark", page);
        Assert.Contains(message, page);
        Assert.DoesNotContain(callbackValue, page);
    }

    static void VerifyAvatar(byte[]? photo, bool validPhoto)
    {
        using var avatar = AccountChrome.CreateAvatar(photo);
        if (!validPhoto)
        {
            Assert.Null(avatar);
            return;
        }

        Assert.NotNull(avatar);
        using var bitmap = SKBitmap.FromImage(avatar);
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
        Assert.Equal(255, bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2).Alpha);
    }

    /// <summary>Cancel clears the pending attempt and allows a new browser sign-in.</summary>
    [Fact]
    public async Task CanRetryAfterCancelingSignIn()
    {
        using var provider = new AccountProvider(correctNonce: true);
        using var http = new HttpClient(provider);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var browserRequests = Channel.CreateUnbounded<Uri>();
        using var account = new Mass4Account(http, url => browserRequests.Writer.TryWrite(new Uri(url)));

        account.SignIn();
        var first = await browserRequests.Reader.ReadAsync(deadline.Token);
        account.CancelSignIn();
        Assert.Equal((null, false, null), account.Snapshot());
        account.SignIn();
        var retry = await browserRequests.Reader.ReadAsync(deadline.Token);
        Assert.True(account.Snapshot().IsSigningIn);
        Assert.NotEqual(first, retry);
    }

    static void VerifyAccountMenu(Mass4Account account, bool signedIn)
    {
        using var chrome = new AccountChrome(account);
        using var surface = SKSurface.Create(new SKImageInfo(800, 600));
        var font = Font.FromFamilyName("sans-serif", 14);
        var input = Substitute.For<IInputHandler>();
        var gui = new Gui { Input = input };

        void Frame() => WorkbenchFrame.Render(gui, surface, font, frame => chrome.Render(frame, null));
        LayoutNode Find(string id) =>
            WorkbenchFrame.Descendants(gui.RootNode!).Single(node => node.Id == "account/" + id);
        void Click(string id)
        {
            input.MousePosition.Returns(Find(id).Rect.Center);
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(true);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(true);
            input.IsMouseButtonUp(GMouseButton.Left).Returns(false);
            Frame();
            input.IsMouseButtonPressed(GMouseButton.Left).Returns(false);
            input.IsMouseButtonDown(GMouseButton.Left).Returns(false);
            input.IsMouseButtonUp(GMouseButton.Left).Returns(true);
            Frame();
            Frame();
        }

        Frame();
        Assert.Equal(signedIn,
            WorkbenchFrame.Descendants(gui.RootNode!).Any(static node => node.Id == "account/avatar"));
        Click("button");
        if (signedIn)
        {
            Assert.True(Find("name").Rect.Y < Find("email").Rect.Y);
            Click("sign-out");
            Assert.Null(account.Snapshot().Profile);
        }
        else
        {
            Assert.True(Find("error").Rect.Y > Find("sign-in").Rect.Y);
        }
    }

    sealed class AccountProvider(bool correctNonce, bool correctSignature = true, string photo = "missing")
        : HttpMessageHandler
    {
        readonly RSA signer = RSA.Create(2048);
        readonly bool photoUnavailable = photo == "unavailable";

        internal string? Nonce { get; set; }
        internal string? Challenge { get; set; }
        internal string? Redirect { get; set; }
        internal byte[]? Photo { get; } = photo switch
        {
            "photo" => BuildPhoto(),
            "invalid" => [1, 2, 3],
            _ => null
        };
        internal int PhotoRequests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/photos/test-account")
            {
                PhotoRequests++;
                Assert.Null(request.Headers.Authorization);
                return PhotoResponse();
            }

            var origin = Mass4OidcClient.Authority;
            var content = request.RequestUri?.AbsolutePath switch
            {
                "/.well-known/openid-configuration" => JsonContent.Create(new
                {
                    issuer = origin,
                    authorization_endpoint = origin + "connect/authorize",
                    token_endpoint = origin + "connect/token",
                    jwks_uri = origin + "keys"
                }),
                "/keys" => JsonContent.Create(new { keys = new[] { SigningKey() } }),
                "/connect/token" => await TokenResponseAsync(request, cancellationToken),
                _ => throw new InvalidOperationException("Unexpected OpenID Connect request.")
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        HttpResponseMessage PhotoResponse()
        {
            if (photoUnavailable)
            {
                throw new HttpRequestException("Simulated photo outage.");
            }

            if (Photo is not { } bytes)
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/webp");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        static byte[] BuildPhoto()
        {
            using var bitmap = new SKBitmap(32, 32);
            bitmap.Erase(SKColors.CornflowerBlue);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Webp, 85);
            return encoded.ToArray();
        }

        async Task<JsonContent> TokenResponseAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = HttpUtility.ParseQueryString(await request.Content!.ReadAsStringAsync(cancellationToken));
            var verifier = Encoding.ASCII.GetBytes(form["code_verifier"]!);
            Assert.Equal(Challenge, Base64Url.EncodeToString(SHA256.HashData(verifier)));
            Assert.Equal("accepted", form["code"]);
            Assert.Equal("authorization_code", form["grant_type"]);
            Assert.Equal(Mass4OidcClient.ClientId, form["client_id"]);
            Assert.Equal(Redirect, form["redirect_uri"]);
            Assert.Null(form["client_secret"]);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var header = Base64Url.EncodeToString("""{"alg":"RS256","kid":"test","typ":"JWT"}"""u8);
            var claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new
            {
                iss = Mass4OidcClient.Authority,
                aud = Mass4OidcClient.ClientId,
                sub = "test-account",
                name = "Example Person",
                email = "person@example.test",
                nonce = correctNonce ? Nonce : "unexpected",
                iat = now,
                exp = now + 120
            }));
            var unsigned = $"{header}.{claims}";
            var signature = signer.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            if (!correctSignature)
            {
                signature[0] ^= 1;
            }

            return JsonContent.Create(new Dictionary<string, string>
            {
                ["id_token"] = $"{unsigned}.{Base64Url.EncodeToString(signature)}"
            });
        }

        Dictionary<string, string> SigningKey()
        {
            var key = signer.ExportParameters(false);
            return new Dictionary<string, string>
            {
                ["kty"] = "RSA",
                ["kid"] = "test",
                ["alg"] = "RS256",
                ["n"] = Base64Url.EncodeToString(key.Modulus),
                ["e"] = Base64Url.EncodeToString(key.Exponent)
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                signer.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
