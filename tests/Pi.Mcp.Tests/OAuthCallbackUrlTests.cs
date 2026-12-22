using Pi.Mcp.OAuth;
using Xunit;

namespace Pi.Mcp.Tests;

/// <summary>上游 1.9.0：OAuth 回调服务器对无法解析的 request target 回 400，而不是从处理器里抛出。</summary>
public class OAuthCallbackUrlTests
{
    private const string Redirect = "http://127.0.0.1:12345/callback";

    [Fact]
    public void AcceptsAbsoluteAndRelativeCallbackTargets()
    {
        Assert.True(OAuthCallbackServer.TryResolveCallbackUrl("/callback?code=abc&state=s", Redirect, out var relative));
        Assert.Equal("/callback", relative.AbsolutePath);
        Assert.Equal("?code=abc&state=s", relative.Query);

        Assert.True(OAuthCallbackServer.TryResolveCallbackUrl(
            "http://127.0.0.1:12345/callback?code=abc", Redirect, out var absolute));
        Assert.Equal("/callback", absolute.AbsolutePath);
        Assert.Equal("?code=abc", absolute.Query);
    }

    [Fact]
    public void RejectsTargetsThatCannotBeParsed()
    {
        Assert.False(OAuthCallbackServer.TryResolveCallbackUrl("http://[::1", Redirect, out _));
        Assert.False(OAuthCallbackServer.TryResolveCallbackUrl("//evil.com/callback", Redirect, out _));
        Assert.False(OAuthCallbackServer.TryResolveCallbackUrl("file:///etc/passwd", Redirect, out _));
        Assert.False(OAuthCallbackServer.TryResolveCallbackUrl(null, Redirect, out _));
    }
}
