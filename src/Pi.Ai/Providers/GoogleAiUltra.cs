using Pi.Ai.Api;
using Pi.Ai.Auth;
using Pi.Ai.Models;
using Pi.Ai.Types;

namespace Pi.Ai.Providers;

/// <summary>
/// 上游 1.9.0：Google AI Ultra 套餐 provider（应用自有 Google OAuth client 注册，非 builtinProviders 之一）。
/// 对应 TS <c>providers/google-ai-ultra.ts</c> 的 <c>googleAiUltraProvider(client)</c>。
/// </summary>
public static class GoogleAiUltra
{
    public const string ProviderId = "google-ai-ultra";
    public const string LoginLabel = "Sign in with Google (AI Ultra)";
    public const string SignedInLabel = "Google AI Ultra plan connected";
    public const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";

    /// <summary>应用注册的 Google OAuth client（配置由宿主提供，密钥不随端口存储）。</summary>
    public sealed record Client(string ClientId, string ClientSecret);

    /// <summary>
    /// 创建 provider。套餐用量不计费，模型目录为固定列表（无模型列表端点）。
    /// 注意：该 provider 不加入内建集合，需宿主显式注册。
    /// </summary>
    public static IProvider Provider(Client client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (string.IsNullOrWhiteSpace(client.ClientId)) throw new ArgumentException("clientId is required", nameof(client));
        return ProviderFactory.Create(new CreateProviderOptions
        {
            Id = ProviderId,
            Name = "Google AI Ultra plan",
            BaseUrl = BaseUrl,
            Auth = new ProviderAuth
            {
                OAuth = new LazyOAuthAuth("Google AI Ultra plan",
                    () => throw new InvalidOperationException(
                        "Google AI Ultra OAuth requires an app-registered client; provide a token-backed credential."),
                    isSubscription: true,
                    loginLabel: LoginLabel,
                    signedInLabel: SignedInLabel),
            },
            Models = BuiltinCatalog.All(ProviderId),
            Api = LazyApis.GoogleGenerativeAiApi(),
        });
    }
}
