using Pi.Ai.Api;
using Pi.Ai.Models;
using Pi.Ai.Providers;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.9.0：Google AI Ultra 套餐 provider（应用自有 OAuth client，非内建）。</summary>
public class GoogleAiUltraProviderTests
{
    [Fact]
    public void ProviderUsesFixedPlanCatalog()
    {
        var provider = GoogleAiUltra.Provider(new GoogleAiUltra.Client("id", "secret"));
        Assert.Equal("google-ai-ultra", provider.Id);
        Assert.Equal("Google AI Ultra plan", provider.Name);
        Assert.Equal(GoogleAiUltra.BaseUrl, provider.BaseUrl);
        Assert.NotNull(provider.Auth?.OAuth);
        Assert.True(provider.Auth!.OAuth!.IsSubscription);
        Assert.Equal("google-interactions", provider.GetModels().First().Api);
        Assert.NotNull(ApiRegistry.GetApiProvider("google-interactions"));

        var models = provider.GetModels();
        Assert.Contains(models, model => model.Id == "gemini-4-hydrogen");
        Assert.Contains(models, model => model.Id == "gemini-4-neon");
        Assert.Contains(models, model => model.Id == "gemini-4-carbon");
        Assert.Contains(models, model => model.Id == "gemini-3.5-flash-lite");
    }

    [Fact]
    public void NotPartOfBuiltinProviders()
    {
        Assert.DoesNotContain(All.BuiltinProviders(), provider => provider.Id == "google-ai-ultra");
    }

    [Fact]
    public void RequiresClientId()
    {
        Assert.Throws<ArgumentException>(() =>
            GoogleAiUltra.Provider(new GoogleAiUltra.Client("", "secret")));
    }
}
