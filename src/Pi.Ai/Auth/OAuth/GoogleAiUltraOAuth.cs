using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Pi.Ai.Providers;
using Pi.Ai.Utils;

namespace Pi.Ai.Auth.OAuth;

/// <summary>
/// Google AI Ultra 套餐 OAuth 登录（Desktop app loopback + PKCE + DPoP RFC 9449）。
/// 对应 TS <c>packages/ai/src/auth/oauth/google-ai-ultra.ts</c>。
/// </summary>
public sealed class GoogleAiUltraOAuth : IOAuthAuth
{
    public const string DefaultAuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string DefaultTokenUrl = "https://oauth2.googleapis.com/token";
    public const string QuotaScope = "https://www.googleapis.com/auth/generative-language.peruserquota";
    private const string Scopes = "openid email profile " + QuotaScope;
    private const string CallbackPath = "/oauth2callback";
    private const int CallbackTimeoutMs = 10 * 60 * 1000;
    private const string SignInAgain = "Your Google AI Ultra plan sign-in is no longer valid. Run /login to sign in again.";
    private const string UnpaidServicesTermsUrl = "https://ai.google.dev/gemini-api/terms#unpaid-services";

    private readonly GoogleAiUltra.Client _client;
    private readonly HttpClient _http;

    public GoogleAiUltraOAuth(GoogleAiUltra.Client client, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (string.IsNullOrWhiteSpace(client.ClientId))
            throw new ArgumentException("clientId is required", nameof(client));
        _client = client;
        _http = httpClient ?? OAuthHttp.Shared;
    }

    /// <summary>时钟（测试注入，epoch 毫秒）。</summary>
    public Func<long> Now { get; set; } = static () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal string AuthorizeUrl { get; set; } = DefaultAuthorizeUrl;

    internal string TokenUrl { get; set; } = DefaultTokenUrl;

    public string Name => "Google AI Ultra plan";

    public bool IsSubscription => true;

    public string? LoginLabel => GoogleAiUltra.LoginLabel;

    public string? SignedInLabel => GoogleAiUltra.SignedInLabel;

    public async Task<Credential.OAuth> LoginAsync(
        ProviderAuthInteraction interaction,
        LoginOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var pkce = Pkce.Generate();
        var state = RandomToken(32);
        var nonce = RandomToken(32);
        var dpopKey = CreateDpopKey();
        string redirectUri = "";

        Task<Credential.OAuth> Finish(string code) =>
            FinishSignInAsync(code, pkce.Verifier, nonce, dpopKey, redirectUri, interaction, cancellationToken);

        using var callback = OAuthCallbackServer<Credential.OAuth>.Start(new OAuthCallbackServerOptions<Credential.OAuth>
        {
            ProviderName = Name,
            Host = "127.0.0.1",
            Port = 0,
            Path = CallbackPath,
            State = state,
            Complete = Finish,
            Signal = interaction.Signal.CanBeCanceled ? interaction.Signal : cancellationToken,
            TimeoutMs = CallbackTimeoutMs,
        });
        redirectUri = callback.RedirectUri;

        var query = await new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = _client.ClientId,
            ["redirect_uri"] = callback.RedirectUri,
            ["response_type"] = "code",
            ["scope"] = Scopes,
            ["code_challenge"] = pkce.Challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["nonce"] = nonce,
        }).ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        interaction.Notify(new AuthEvent.AuthUrl($"{AuthorizeUrl}?{query}"));
        interaction.Notify(new AuthEvent.Info(
            "Requests on the Google AI Ultra plan follow Google's Unpaid Services terms: Google may log and review prompts and responses.",
            [new AuthInfoLink(UnpaidServicesTermsUrl, "Unpaid Services terms")]));

        var result = await OAuthCallbackFlow.WaitForCallbackOrManualInput(
            interaction,
            callback,
            new ManualPrompt(
                "Continue with Google in your browser. If the browser is on another machine, paste the final URL from its address bar here:",
                callback.RedirectUri)).ConfigureAwait(false);

        if (result is CallbackOrManualInput<Credential.OAuth>.Callback cb)
            return cb.Value;

        var manual = ((CallbackOrManualInput<Credential.OAuth>.Manual)result).Input.Trim();
        var url = new Uri(manual);
        var paramsMap = System.Web.HttpUtility.ParseQueryString(url.Query);
        if (paramsMap["state"] != state)
            throw new InvalidOperationException("Sign-in state mismatch");
        var error = paramsMap["error"];
        if (error == "access_denied")
            throw new InvalidOperationException("Sign-in was canceled");
        if (!string.IsNullOrEmpty(error))
            throw new InvalidOperationException($"Google sign-in failed: {error}");
        var code = paramsMap["code"];
        if (string.IsNullOrEmpty(code))
            throw new InvalidOperationException("Missing authorization code");
        return await Finish(code).ConfigureAwait(false);
    }

    public async Task<Credential.OAuth> RefreshAsync(
        Credential.OAuth credential,
        CancellationToken cancellationToken = default)
    {
        var dpopKey = ReadDpopKey(credential);
        string? nonce = credential.DpopNonce;
        long? iat = null;

        var result = await PostRefreshAsync(credential.Refresh, dpopKey, nonce, iat, cancellationToken).ConfigureAwait(false);
        for (var retry = 0; retry < 2; retry++)
        {
            if (result.Body.Str("error") == "use_dpop_nonce" && !string.IsNullOrEmpty(result.Nonce) && nonce != result.Nonce)
            {
                nonce = result.Nonce;
            }
            else if (result.Body.Str("error") == "invalid_dpop_proof" && iat is null && result.ServerTime is { } serverTime)
            {
                iat = serverTime;
            }
            else
            {
                break;
            }
            result = await PostRefreshAsync(credential.Refresh, dpopKey, nonce, iat, cancellationToken).ConfigureAwait(false);
        }

        var access = result.Body.Str("access_token");
        if (result.Status != 200 || string.IsNullOrEmpty(access))
        {
            var err = result.Body.Str("error");
            if (err is "invalid_grant" or "unauthorized_client")
                throw new InvalidOperationException(SignInAgain);
            throw DescribeTokenError("Google token refresh failed", result.Status, result.Body);
        }

        var updatedNonce = result.Nonce ?? nonce;
        return new Credential.OAuth(credential.Refresh, access, AccessExpiry(result.Body))
        {
            DpopKey = (JsonObject)dpopKey.DeepClone(),
            DpopNonce = updatedNonce,
        };
    }

    public Task<ModelAuth> ToAuthAsync(Credential.OAuth credential, CancellationToken cancellationToken = default)
        => Task.FromResult(new ModelAuth
        {
            Headers = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Authorization"] = $"Bearer {credential.Access}",
            },
        });

    internal async Task<Credential.OAuth> FinishSignInAsync(
        string code,
        string verifier,
        string nonce,
        JsonObject dpopKey,
        string redirectUri,
        ProviderAuthInteraction interaction,
        CancellationToken cancellationToken)
    {
        interaction.Notify(new AuthEvent.Progress("Finishing sign-in..."));
        // 授权码交换的 jti 必须为授权码的 SHA-256 base64url；随机 jti 会失败并烧毁一次性 code。
        var jti = Pkce.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
        var dpop = CreateDpopProof(dpopKey, jti, nonce: null, iat: Now() / 1000, TokenUrl);
        var (status, body, _, _) = await PostTokenAsync(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["code_verifier"] = verifier,
                ["redirect_uri"] = redirectUri,
            },
            dpop,
            cancellationToken).ConfigureAwait(false);

        var access = body.Str("access_token");
        var refresh = body.Str("refresh_token");
        if (status != 200 || string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh))
            throw DescribeTokenError("Google sign-in failed", status, body);

        var scopeText = body.Str("scope") ?? "";
        if (!scopeText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(QuotaScope, StringComparer.Ordinal))
            throw new InvalidOperationException("Google did not grant access to the Google AI Ultra plan. Try signing in again.");

        CheckIdToken(body.Str("id_token"), nonce, _client.ClientId, Now());

        return new Credential.OAuth(refresh, access, AccessExpiry(body))
        {
            DpopKey = (JsonObject)dpopKey.DeepClone(),
        };
    }

    private Task<(int Status, JsonObject Body, string? Nonce, long? ServerTime)> PostRefreshAsync(
        string refreshToken,
        JsonObject dpopKey,
        string? nonce,
        long? iat,
        CancellationToken cancellationToken)
    {
        var proof = CreateDpopProof(dpopKey, RandomToken(24), nonce, iat ?? (Now() / 1000), TokenUrl);
        return PostTokenAsync(
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
            },
            proof,
            cancellationToken);
    }

    private async Task<(int Status, JsonObject Body, string? Nonce, long? ServerTime)> PostTokenAsync(
        Dictionary<string, string> parameters,
        string dpop,
        CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>(parameters, StringComparer.Ordinal)
        {
            ["client_id"] = _client.ClientId,
            ["client_secret"] = _client.ClientSecret,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(form),
        };
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("DPoP", dpop);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(linked.Token).ConfigureAwait(false);
        JsonObject body;
        try
        {
            body = JsonNode.Parse(text) as JsonObject
                ?? new JsonObject { ["error"] = $"HTTP {(int)response.StatusCode}", ["error_description"] = text };
        }
        catch
        {
            body = new JsonObject { ["error"] = $"HTTP {(int)response.StatusCode}", ["error_description"] = text };
        }

        string? nonce = response.Headers.TryGetValues("dpop-nonce", out var nonceValues)
            ? nonceValues.FirstOrDefault()
            : null;
        long? serverTime = response.Headers.Date is { } date ? date.ToUnixTimeSeconds() : null;
        return ((int)response.StatusCode, body, nonce, serverTime);
    }

    internal static JsonObject CreateDpopKey()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var p = ecdsa.ExportParameters(includePrivateParameters: true);
        return new JsonObject
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["x"] = Pkce.Base64UrlEncode(p.Q.X!),
            ["y"] = Pkce.Base64UrlEncode(p.Q.Y!),
            ["d"] = Pkce.Base64UrlEncode(p.D!),
        };
    }

    /// <summary>
    /// 使用 P-256 私钥签发 ES256 DPoP proof（raw 64 字节 R||S，非 DER）。
    /// header 中的 <c>jwk</c> 仅包含公开字段 <c>kty</c>/<c>crv</c>/<c>x</c>/<c>y</c>。
    /// </summary>
    internal static string CreateDpopProof(JsonObject key, string jti, string? nonce, long iat, string htu)
    {
        var kty = key.Str("kty") ?? throw new InvalidOperationException(SignInAgain);
        var crv = key.Str("crv") ?? throw new InvalidOperationException(SignInAgain);
        var x = key.Str("x") ?? throw new InvalidOperationException(SignInAgain);
        var y = key.Str("y") ?? throw new InvalidOperationException(SignInAgain);
        var d = key.Str("d") ?? throw new InvalidOperationException(SignInAgain);

        var header = new JsonObject
        {
            ["typ"] = "dpop+jwt",
            ["alg"] = "ES256",
            ["jwk"] = new JsonObject
            {
                ["kty"] = kty,
                ["crv"] = crv,
                ["x"] = x,
                ["y"] = y,
            },
        };
        var payload = new JsonObject
        {
            ["jti"] = jti,
            ["htm"] = "POST",
            ["htu"] = htu,
            ["iat"] = iat,
        };
        if (!string.IsNullOrEmpty(nonce))
            payload["nonce"] = nonce;

        var input = $"{Pkce.Base64UrlEncode(Encoding.UTF8.GetBytes(header.ToJsonString()))}.{Pkce.Base64UrlEncode(Encoding.UTF8.GetBytes(payload.ToJsonString()))}";
        using var ecdsa = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = Base64UrlDecode(x),
                Y = Base64UrlDecode(y),
            },
            D = Base64UrlDecode(d),
        });
        var signature = ecdsa.SignData(
            Encoding.UTF8.GetBytes(input),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{input}.{Pkce.Base64UrlEncode(signature)}";
    }

    internal static void CheckIdToken(string? idToken, string nonce, string clientId, long nowMs)
    {
        if (string.IsNullOrEmpty(idToken))
            throw new InvalidOperationException("Google sign-in returned no ID token");
        var parts = idToken.Split('.');
        if (parts.Length < 2)
            throw new InvalidOperationException("Google sign-in returned an ID token that failed validation");
        JsonObject? claims;
        try
        {
            claims = JsonNode.Parse(Encoding.UTF8.GetString(Base64UrlDecode(parts[1]))) as JsonObject;
        }
        catch
        {
            throw new InvalidOperationException("Google sign-in returned an ID token that failed validation");
        }
        if (claims is null)
            throw new InvalidOperationException("Google sign-in returned an ID token that failed validation");

        var iss = claims.Str("iss");
        var aud = claims.Str("aud");
        var exp = claims.Num("exp") ?? 0;
        var claimNonce = claims.Str("nonce");
        var issuerOk = iss is "https://accounts.google.com" or "accounts.google.com";
        var notExpired = exp * 1000 > nowMs - 60_000;
        if (!issuerOk || aud != clientId || claimNonce != nonce || !notExpired)
            throw new InvalidOperationException("Google sign-in returned an ID token that failed validation");
    }

    private static JsonObject ReadDpopKey(Credential.OAuth credential)
    {
        var key = credential.DpopKey;
        if (key is null
            || key.Str("kty") is null
            || key.Str("crv") is null
            || key.Str("x") is null
            || key.Str("y") is null
            || key.Str("d") is null)
        {
            throw new InvalidOperationException(SignInAgain);
        }
        return key;
    }

    private long AccessExpiry(JsonObject body)
    {
        var expiresIn = body.Num("expires_in") ?? 3599;
        return Now() + (long)(expiresIn * 1000);
    }

    private static Exception DescribeTokenError(string prefix, int status, JsonObject body)
    {
        var error = body.Str("error") ?? "";
        var description = body.Str("error_description") ?? "";
        return new InvalidOperationException($"{prefix}: {status} {error} {description}".Trim());
    }

    private static string RandomToken(int byteLength)
        => Pkce.Base64UrlEncode(RandomNumberGenerator.GetBytes(byteLength));

    private static byte[] Base64UrlDecode(string input)
    {
        var padded = input.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}
