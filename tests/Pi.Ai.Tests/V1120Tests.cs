using Pi.Ai.Api;
using Pi.Ai.Auth;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Providers;
using Xunit;

namespace Pi.Ai.Tests;

public sealed class V1120Tests
{
    [Theory]
    [InlineData("radius", true)]
    [InlineData("openrouter", true)]
    [InlineData("anthropic", false)]
    public void IsPreferredProvider_MatchesUpstreamOrder(string id, bool expected)
        => Assert.Equal(expected, PreferredProviders.IsPreferredProvider(id));

    [Fact]
    public void CompareByIdName_PrefersRadiusThenOpenRouterThenAlphabetical()
    {
        Assert.True(PreferredProviders.CompareByIdName("radius", "Radius", "openrouter", "OpenRouter") < 0);
        Assert.True(PreferredProviders.CompareByIdName("openrouter", "OpenRouter", "anthropic", "Anthropic") < 0);
        Assert.True(PreferredProviders.CompareByIdName("anthropic", "Anthropic", "zai", "Z.ai") < 0);
    }

    [Fact]
    public void DeviceCodeEvent_CarriesVerificationUriComplete()
    {
        var ev = new AuthEvent.DeviceCode(
            "ABCD",
            "https://example.test/device",
            VerificationUriComplete: "https://example.test/device?user_code=ABCD");
        Assert.Equal("https://example.test/device?user_code=ABCD", ev.VerificationUriComplete);
    }

    [Fact]
    public void GoogleInteractionsErrors_UseGenericSignInAgain()
    {
        var error = GoogleInteractionsErrors.ClassifyGoogleInteractionsError(401, null, "{}", "gemini-helium");
        Assert.Contains("Please sign in again", error.Message);
        Assert.DoesNotContain("/login", error.Message);
    }

    [Fact]
    public void AuthorizationCodeFromRedirect_ParsesPastedGoogleRedirect()
    {
        var code = OAuthCallbackFlow.AuthorizationCodeFromRedirect(
            "https://localhost/oauth2callback?state=abc&code=the-code",
            "Google AI Ultra plan",
            "abc");
        Assert.Equal("the-code", code);
    }
}