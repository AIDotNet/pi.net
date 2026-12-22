using Pi.Ai.Auth;
using Pi.Ai.Models;
using Pi.Ai.Providers;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 v1.11.0 的 ai / agent 契约与目录数据变更。</summary>
public class V1110Tests
{
    [Fact]
    public void MergeHeaders_IsPublicAndCaseInsensitive()
    {
        var merged = Pi.Ai.Models.Models.MergeHeaders(
            new Dictionary<string, string?> { ["Authorization"] = "Bearer old", ["X-Keep"] = "1" },
            new Dictionary<string, string?> { ["authorization"] = "Bearer new" });

        Assert.NotNull(merged);
        Assert.Equal("Bearer new", merged["authorization"]);
        Assert.DoesNotContain("Authorization", merged.Keys);
        Assert.Equal("1", merged["X-Keep"]);
    }

    [Fact]
    public void AuthPromptSelect_SupportsDefaultOption()
    {
        var prompt = new AuthPrompt.Select("Pick", [new AuthSelectOption("browser", "Browser")], Default: "browser");
        Assert.Equal("browser", prompt.Default);
        Assert.Null(new AuthPrompt.Select("Pick", [new AuthSelectOption("browser", "Browser")]).Default);
    }

    [Fact]
    public void OAuthCredential_CarriesIssuingGateway()
    {
        var credential = System.Text.Json.JsonSerializer.Deserialize<Credential.OAuth>(
            """{"refresh":"r","access":"a","expires":1,"gateway":"https://gateway.example"}""");
        Assert.NotNull(credential);
        Assert.Equal("https://gateway.example", credential.Gateway);
    }

    [Fact]
    public async Task ModelsStoreEntry_RoundTripsSource()
    {
        var store = new InMemoryModelsStore();
        var entry = new ModelsStoreEntry
        {
            Models = [],
            Source = "https://gateway.example/v1/models",
        };
        await store.WriteAsync("radius", entry);
        var read = await store.ReadAsync("radius");
        Assert.Equal("https://gateway.example/v1/models", read!.Source);
    }

    [Fact]
    public void ProviderFactory_ExposesDeclaredApisAndDefaultModel()
    {
        var provider = ProviderFactory.Create(new CreateProviderOptions
        {
            Id = "dynamic",
            ChatApis = ["openai-completions", "llama-cpp-completions"],
            ClassifierApis = ["llama-cpp-classify"],
            ImageApis = ["pi-image"],
            GetDefaultModelId = () => "recommended-model",
            Api = new Pi.Ai.Types.ProviderStreams
            {
                Stream = (_, _, _) => throw new System.NotImplementedException(),
                StreamSimple = (_, _, _) => throw new System.NotImplementedException(),
            },
        });
        Assert.Equal(["openai-completions", "llama-cpp-completions"], provider.ChatApis);
        Assert.Equal(["llama-cpp-classify"], provider.ClassifierApis);
        Assert.Equal(["pi-image"], provider.ImageApis);
        Assert.Equal("recommended-model", provider.GetDefaultModelId());
    }

    [Fact]
    public void Claude56_AndGeminiHelium_AreCatalogued()
    {
        var anthropic = ModelCatalog.LoadFromResource("anthropic");
        Assert.True(anthropic.ChatModels.ContainsKey("claude-opus-5-6"));
        Assert.True(anthropic.ChatModels.ContainsKey("claude-sonnet-5-6"));
        var opus56 = anthropic.ChatModels["claude-opus-5-6"];
        Assert.Equal(4, opus56.Cost!.Input);
        Assert.Equal(20, opus56.Cost.Output);

        var ultra = ModelCatalog.LoadFromResource("google-ai-ultra");
        Assert.True(ultra.ChatModels.ContainsKey("gemini-helium"));
        Assert.Equal("Gemini Helium", ultra.ChatModels["gemini-helium"].Name);
        Assert.Equal("Gemini Hydrogen", ultra.ChatModels["gemini-4-hydrogen"].Name);
        Assert.Equal("Gemini Neon", ultra.ChatModels["gemini-4-neon"].Name);
        Assert.Equal("Gemini Carbon", ultra.ChatModels["gemini-4-carbon"].Name);
    }

    [Fact]
    public void Clef2_ClassifierHas32ImageLimit()
    {
        var classifiers = ModelCatalog.LoadFromResource("cloudflare-workers-ai").ClassifierModels;
        Assert.True(classifiers.ContainsKey("@cf/cloudflare/clef-2"));
        Assert.Equal(32, classifiers["@cf/cloudflare/clef-2"].InputLimits?.Images?.MaxPerRequest);
        Assert.Equal(4, classifiers["@cf/cloudflare/clef"].InputLimits?.Images?.MaxPerRequest);
    }

    [Fact]
    public void GeminiFlashLatest_HasOwnPricingAndNoMinimalLevel()
    {
        var model = ModelCatalog.LoadFromResource("google").ChatModels["gemini-flash-latest"];
        Assert.Equal(0.75, model.Cost!.Input);
        Assert.Equal(3.75, model.Cost.Output);
        Assert.Null(model.ThinkingLevelMap!["minimal"]);
    }
}
