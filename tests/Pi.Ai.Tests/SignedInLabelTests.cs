using Pi.Ai.Auth;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.9.0：OAuth auth 的 signedInLabel 自定义登录成功文案，缺省为 "Logged in to &lt;provider&gt;"。</summary>
public class SignedInLabelTests
{
    private sealed class StubOAuth(string name, string? signedInLabel = null) : IOAuthAuth
    {
        public string Name { get; } = name;
        public bool IsSubscription => false;
        public string? SignedInLabel { get; } = signedInLabel;
        public Task<Credential.OAuth> LoginAsync(ProviderAuthInteraction interaction,
            LoginOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<Credential.OAuth> RefreshAsync(Credential.OAuth credential,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ModelAuth> ToAuthAsync(Credential.OAuth credential,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Fact]
    public void DefaultsToLoggedinToProvider()
    {
        Assert.Equal("Logged in to GitHub Copilot", ((IOAuthAuth)new StubOAuth("GitHub Copilot")).SignedInText);
    }

    [Fact]
    public void UsesExplicitSignedInLabel()
    {
        Assert.Equal("Signed in to your workspace",
            ((IOAuthAuth)new StubOAuth("Radius", "Signed in to your workspace")).SignedInText);
    }

    [Fact]
    public void LazyOAuthAuthPassesTheLabelThrough()
    {
        var lazy = new LazyOAuthAuth("Radius", () => new StubOAuth("Radius", "Welcome"),
            signedInLabel: "Welcome");
        Assert.Equal("Welcome", ((IOAuthAuth)lazy).SignedInText);
    }
}
