using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Pi.Ai.Auth;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Providers;
using Xunit;

namespace Pi.Ai.Tests;

public class GoogleAiUltraOAuthTests
{
    private sealed class NoopInteraction : IAuthInteraction
    {
        public Task<string> PromptAsync(AuthPrompt prompt, CancellationToken cancellationToken = default) => Task.FromResult("");
        public void Notify(AuthEvent @event) { }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, int, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int _calls;
        public List<string> DpopProofs { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var idx = Interlocked.Increment(ref _calls) - 1;
            DpopProofs.Add(request.Headers.GetValues("DPoP").Single());
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            return await respond(request, idx);
        }
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(padded);
    }

    private static string MakeIdToken(string iss, string aud, string nonce, long expSeconds)
    {
        var header = Pkce.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"alg":"RS256"}"""));
        var payload = new JsonObject
        {
            ["iss"] = iss,
            ["aud"] = aud,
            ["nonce"] = nonce,
            ["exp"] = expSeconds,
        };
        return $"{header}.{Pkce.Base64UrlEncode(Encoding.UTF8.GetBytes(payload.ToJsonString()))}.sig";
    }

    [Fact]
    public void CreateDpopProofUsesPublicJwkOnlyAndVerifiableRawEcdsaSignature()
    {
        var key = GoogleAiUltraOAuth.CreateDpopKey();
        var proof = GoogleAiUltraOAuth.CreateDpopProof(key, "jti-123", "nonce-1", 1700000000, GoogleAiUltraOAuth.DefaultTokenUrl);
        var parts = proof.Split('.');
        Assert.Equal(3, parts.Length);

        var header = JsonNode.Parse(Base64UrlDecode(parts[0]))!.AsObject();
        Assert.Equal("dpop+jwt", header["typ"]?.GetValue<string>());
        Assert.Equal("ES256", header["alg"]?.GetValue<string>());
        var jwk = header["jwk"]!.AsObject();
        Assert.Equal(["kty", "crv", "x", "y"], jwk.Select(kv => kv.Key).ToArray());
        Assert.False(jwk.ContainsKey("d"));

        var sig = Base64UrlDecode(parts[2]);
        Assert.Equal(64, sig.Length);

        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = Base64UrlDecode(jwk["x"]!.GetValue<string>()),
                Y = Base64UrlDecode(jwk["y"]!.GetValue<string>()),
            },
        });
        Assert.True(ecdsa.VerifyData(
            Encoding.UTF8.GetBytes($"{parts[0]}.{parts[1]}"),
            sig,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public async Task FinishSignInHashesCodeIntoJtiAndValidatesScopeAndIdToken()
    {
        var nowMs = 1_700_000_000_000L;
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new JsonObject
            {
                ["access_token"] = "access-1",
                ["refresh_token"] = "refresh-1",
                ["expires_in"] = 3600,
                ["scope"] = $"openid email {GoogleAiUltraOAuth.QuotaScope}",
                ["id_token"] = MakeIdToken("https://accounts.google.com", "cid", "nonce-1", nowMs / 1000 + 600),
            }.ToJsonString(), Encoding.UTF8, "application/json"),
        }));
        using var http = new HttpClient(handler);
        var oauth = new GoogleAiUltraOAuth(new GoogleAiUltra.Client("cid", "secret"), http) { Now = () => nowMs };
        var dpopKey = GoogleAiUltraOAuth.CreateDpopKey();
        var interaction = new ProviderAuthInteraction(new NoopInteraction());

        var cred = await oauth.FinishSignInAsync("auth-code-xyz", "verifier", "nonce-1", dpopKey, "http://127.0.0.1:1234/oauth2callback", interaction, CancellationToken.None);

        Assert.Equal("access-1", cred.Access);
        Assert.Equal("refresh-1", cred.Refresh);
        Assert.NotNull(cred.DpopKey);
        var payloadPart = handler.DpopProofs[0].Split('.')[1];
        var payload = JsonNode.Parse(Base64UrlDecode(payloadPart))!.AsObject();
        var expectedJti = Pkce.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes("auth-code-xyz")));
        Assert.Equal(expectedJti, payload["jti"]?.GetValue<string>());

        var auth = await oauth.ToAuthAsync(cred);
        Assert.Equal("Bearer access-1", auth.Headers!["Authorization"]);
    }

    [Fact]
    public async Task FinishSignInRejectsMissingQuotaScopeAndBadIdToken()
    {
        var nowMs = 1_700_000_000_000L;
        var missingScopeHandler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(new JsonObject
            {
                ["access_token"] = "a",
                ["refresh_token"] = "r",
                ["scope"] = "openid email",
                ["id_token"] = MakeIdToken("https://accounts.google.com", "cid", "n", nowMs / 1000 + 600),
            }.ToJsonString(), Encoding.UTF8, "application/json"),
        }));
        using var http = new HttpClient(missingScopeHandler);
        var oauth = new GoogleAiUltraOAuth(new GoogleAiUltra.Client("cid", "secret"), http) { Now = () => nowMs };
        var interaction = new ProviderAuthInteraction(new NoopInteraction());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            oauth.FinishSignInAsync("code", "v", "n", GoogleAiUltraOAuth.CreateDpopKey(), "http://127.0.0.1/oauth2callback", interaction, CancellationToken.None));

        Assert.Throws<InvalidOperationException>(() => GoogleAiUltraOAuth.CheckIdToken(MakeIdToken("https://evil.test", "cid", "n", nowMs / 1000 + 600), "n", "cid", nowMs));
        Assert.Throws<InvalidOperationException>(() => GoogleAiUltraOAuth.CheckIdToken(MakeIdToken("https://accounts.google.com", "wrong", "n", nowMs / 1000 + 600), "n", "cid", nowMs));
        Assert.Throws<InvalidOperationException>(() => GoogleAiUltraOAuth.CheckIdToken(MakeIdToken("https://accounts.google.com", "cid", "wrong", nowMs / 1000 + 600), "n", "cid", nowMs));
        Assert.Throws<InvalidOperationException>(() => GoogleAiUltraOAuth.CheckIdToken(MakeIdToken("https://accounts.google.com", "cid", "n", nowMs / 1000 - 120), "n", "cid", nowMs));
    }

    [Fact]
    public async Task RefreshRetriesDpopNonceAndClockSkewAndHandlesInvalidGrant()
    {
        var serverTime = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var handler = new StubHandler((_, idx) =>
        {
            if (idx == 0)
            {
                var r = new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":"use_dpop_nonce"}""", Encoding.UTF8, "application/json"),
                };
                r.Headers.TryAddWithoutValidation("dpop-nonce", "nonce-server-1");
                return Task.FromResult(r);
            }
            if (idx == 1)
            {
                var r = new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":"invalid_dpop_proof"}""", Encoding.UTF8, "application/json"),
                };
                r.Headers.Date = serverTime;
                return Task.FromResult(r);
            }
            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"access-2","expires_in":1800}""", Encoding.UTF8, "application/json"),
            };
            ok.Headers.TryAddWithoutValidation("dpop-nonce", "nonce-server-2");
            return Task.FromResult(ok);
        });
        using var http = new HttpClient(handler);
        var oauth = new GoogleAiUltraOAuth(new GoogleAiUltra.Client("cid", "secret"), http)
        {
            Now = () => (serverTime.ToUnixTimeSeconds() + 120) * 1000,
        };
        var initial = new Credential.OAuth("refresh-1", "access-old", 0)
        {
            DpopKey = GoogleAiUltraOAuth.CreateDpopKey(),
        };

        var refreshed = await oauth.RefreshAsync(initial);
        Assert.Equal("access-2", refreshed.Access);
        Assert.Equal("nonce-server-2", refreshed.DpopNonce);
        Assert.Equal(3, handler.DpopProofs.Count);

        var secondPayload = JsonNode.Parse(Base64UrlDecode(handler.DpopProofs[1].Split('.')[1]))!.AsObject();
        Assert.Equal("nonce-server-1", secondPayload["nonce"]?.GetValue<string>());
        var thirdPayload = JsonNode.Parse(Base64UrlDecode(handler.DpopProofs[2].Split('.')[1]))!.AsObject();
        Assert.Equal(serverTime.ToUnixTimeSeconds(), thirdPayload["iat"]?.GetValue<long>());

        var revokedHandler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":"invalid_grant"}""", Encoding.UTF8, "application/json"),
        }));
        using var revokedHttp = new HttpClient(revokedHandler);
        var revokedOauth = new GoogleAiUltraOAuth(new GoogleAiUltra.Client("cid", "secret"), revokedHttp);
        var err = await Assert.ThrowsAsync<InvalidOperationException>(() => revokedOauth.RefreshAsync(initial));
        Assert.Contains("Run /login to sign in again.", err.Message);
    }
}
