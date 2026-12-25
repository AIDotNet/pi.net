using Pi.Ai.Auth;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Providers;
using Pi.Ai.Providers.Classifiers;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>v1.11.0 缺口补齐回归测试：ClassifierApiRegistry、OAuthPage 主题、CheckAuth 不刷新过期 OAuth、Radius 隔离。</summary>
public sealed class V1110ParityTests
{
    [Fact]
    public void ClassifierApiRegistry_RegistersAllFiveBuiltins()
    {
        RegisterBuiltins.RegisterAll();

        string[] expectedApis =
        [
            "cloudflare-workers-ai-system-one",
            "llama-cpp-classify",
            "openai-decisions",
            "pi-decision",
            "typesafe-system-one",
        ];

        foreach (var api in expectedApis)
        {
            Assert.NotNull(ClassifierApiRegistry.Get(api));
        }
    }

    [Fact]
    public void OAuthPage_EmitsLightDarkResponsiveCssAndCompleteHtml()
    {
        Assert.Contains("color-scheme: light dark", OAuthPage.Style);
        Assert.Contains("@media (prefers-color-scheme: dark)", OAuthPage.Style);

        var html = OAuthPage.PageHtml(new OAuthPageOptions(
            Title: "Sign in",
            Heading: "Connected",
            Message: "You can close this tab."));
        Assert.Contains("<meta name=\"color-scheme\" content=\"light dark\" />", html);
        Assert.Contains("<h1>Connected</h1>", html);
        Assert.Contains("You can close this tab.", html);
    }

    [Fact]
    public async Task ModelsAuth_CheckAuthAsync_DoesNotRefreshExpiredOAuth()
    {
        var refreshCalled = false;
        var provider = new OAuthOnlyTestProvider(onRefresh: () => refreshCalled = true);
        var store = new InMemoryCredentialStore();
        await store.ModifyAsync("test-oauth", _ => Task.FromResult<Credential?>(new Credential.OAuth(
            Refresh: "refresh-token",
            Access: "expired-access",
            Expires: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 60_000)));

        var models = new Models.Models(new CreateModelsOptions { Credentials = store });
        models.SetProvider(provider);

        var check = await models.CheckAuthAsync("test-oauth");
        Assert.NotNull(check);
        Assert.Equal(CredentialKind.OAuth, check!.Type);
        Assert.False(refreshCalled);
    }

    [Fact]
    public async Task RadiusProvider_ExposesCapabilitiesAndIsolatesCrossGatewayCredentials()
    {
        var provider = Radius.Provider(new RadiusProviderOptions
        {
            Id = "radius-staging",
            Name = "Radius Staging",
            Gateway = "https://staging.radius.invalid",
        });

        Assert.True(provider.HasDynamicDefaultModel);
        Assert.Contains("pi-messages", provider.ChatApis!);
        Assert.Contains("pi-decision", provider.ClassifierApis!);
        Assert.Contains("pi-image", provider.ImageApis!);

        // 来自其它网关的 OAuth 凭据必须被拒绝，不能把 token 发往错误网关。
        var wrongGatewayCred = new Credential.OAuth(
            Refresh: "r",
            Access: "a",
            Expires: DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 600_000)
        {
            Gateway = "https://other.radius.invalid",
        };

        var error = await Assert.ThrowsAsync<ModelsError>(async () =>
        {
            await provider.RefreshModels!(new RefreshModelsContext
            {
                Credential = wrongGatewayCred,
                AllowNetwork = true,
                Signal = CancellationToken.None,
                Publish = _ => Task.FromResult(true),
            });
        });
        Assert.Equal(ModelsErrorCode.OAuth, error.Code);
        Assert.Contains("This Radius sign-in is from", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class OAuthOnlyTestProvider(Action onRefresh) : IProvider
    {
        public string Id => "test-oauth";
        public string Name => "Test OAuth";
        public string? BaseUrl => "https://example.invalid";
        public ProviderAuth Auth => new() { OAuth = new StubOAuth(onRefresh) };
        public IReadOnlyList<ModelSpec> GetModels() => [];
        public IAssistantMessageEventStream Stream(ModelSpec model, IReadOnlyList<ChatMessage> context,
            IReadOnlyDictionary<string, object?>? options = null) => throw new NotSupportedException();
        public IAssistantMessageEventStream StreamSimple(ModelSpec model, IReadOnlyList<ChatMessage> context,
            IReadOnlyDictionary<string, object?>? options = null) => throw new NotSupportedException();

        private sealed class StubOAuth(Action onRefresh) : IOAuthAuth
        {
            public string Name => "Stub OAuth";
            public bool IsSubscription => false;
            public Task<Credential.OAuth> LoginAsync(ProviderAuthInteraction interaction,
                LoginOptions? options = null, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task<Credential.OAuth> RefreshAsync(Credential.OAuth credential,
                CancellationToken cancellationToken = default)
            {
                onRefresh();
                return Task.FromResult(credential);
            }
            public Task<ModelAuth> ToAuthAsync(Credential.OAuth credential,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new ModelAuth { ApiKey = credential.Access });
        }
    }
}
