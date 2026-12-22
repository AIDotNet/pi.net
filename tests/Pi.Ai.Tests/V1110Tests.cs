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

    [Fact]
    public void GoogleCompatFlags_OverrideIdBasedDetection()
    {
        var helium = new ModelSpec
        {
            Id = "gemini-helium", Name = "Gemini Helium", Api = "google-generative-ai",
            Provider = "google", BaseUrl = "", Reasoning = true, ContextWindow = 1, MaxTokens = 1,
            Compat = new System.Text.Json.Nodes.JsonObject
            {
                ["thinkingConfig"] = "level",
                ["requiresToolCallId"] = true,
                ["supportsStrictMode"] = true,
            },
        };
        Assert.True(Pi.Ai.Api.GoogleShared.UsesGoogleThinkingLevel(helium));
        Assert.True(Pi.Ai.Api.GoogleShared.RequiresToolCallId(helium));
        Assert.True(Pi.Ai.Api.GoogleShared.SupportsGoogleStrictToolSampling(helium));

        // 未设置 compat 时回退到模型 ID 检查：无版本号的 gemini-helium 按旧规则仍为 false。
        var plain = new ModelSpec
        {
            Id = "gemini-helium", Name = "Gemini Helium", Api = "google-generative-ai",
            Provider = "google", BaseUrl = "", Reasoning = true, ContextWindow = 1, MaxTokens = 1,
        };
        Assert.False(Pi.Ai.Api.GoogleShared.UsesGoogleThinkingLevel(plain));
        Assert.False(Pi.Ai.Api.GoogleShared.RequiresToolCallId(plain));
        Assert.False(Pi.Ai.Api.GoogleShared.SupportsGoogleStrictToolSampling(plain));
        // 主版本号检查不再锚定开头（带 vendor 前缀的 ID）。
        Assert.True(Pi.Ai.Api.GoogleShared.RequiresToolCallId("vendor-gemini-4-argon"));
        Assert.Equal(4, Pi.Ai.Api.GoogleShared.GetGeminiMajorVersion("vendor-gemini-4-argon"));
    }

    [Fact]
    public void GoogleCatalog_SetsCompatFlagsOnGeminiModels()
    {
        var google = ModelCatalog.LoadFromResource("google");
        Assert.Equal("level", google.ChatModels["gemini-3-flash-preview"].Compat!["thinkingConfig"]!.GetValue<string>());
        Assert.True(google.ChatModels["gemini-3-flash-preview"].Compat!["requiresToolCallId"]!.GetValue<bool>());
        Assert.True(google.ChatModels["gemini-3-flash-preview"].Compat!["supportsStrictMode"]!.GetValue<bool>());
        Assert.Equal("budget", google.ChatModels["gemini-2.5-pro"].Compat!["thinkingConfig"]!.GetValue<string>());
        Assert.Equal("level", google.ChatModels["gemini-flash-latest"].Compat!["thinkingConfig"]!.GetValue<string>());

        var vertex = ModelCatalog.LoadFromResource("google-vertex");
        Assert.True(vertex.ChatModels["gemini-3-flash-preview"].Compat!["requiresToolCallId"]!.GetValue<bool>());
        Assert.Equal("budget", vertex.ChatModels["gemini-2.5-flash"].Compat!["thinkingConfig"]!.GetValue<string>());
    }

    [Fact]
    public void StrictToolRejectionReason_RecognizesLimitsAndSchemaKeywords()
    {
        Assert.Equal("strict_tool_limits_exceeded",
            Pi.Ai.Api.StrictToolLimits.StrictToolRejectionReason("Too many strict tools (21)"));
        Assert.Equal("strict_tool_schema_unsupported",
            Pi.Ai.Api.StrictToolLimits.StrictToolRejectionReason(
                "tools.x.input_schema: property 'x-order' at '#/properties/title' is not supported, because it is not a JSON Schema keyword. Remove it."));
        Assert.Null(Pi.Ai.Api.StrictToolLimits.StrictToolRejectionReason("Invalid model"));
    }

    [Fact]
    public void SchemaEnforcementFailed_IsRetryableError()
    {
        Assert.Equal(Pi.Ai.Types.StopReason.Error,
            Pi.Ai.Api.AnthropicMessages.MapStopReason("schema_enforcement_failed"));
        const string message = "Claude's output did not match a strict schema (schema_enforcement_failed); the request can be sent again";
        var failed = new Pi.Ai.Types.AssistantMessage([], Pi.Ai.Types.StopReason.Error, message);
        Assert.True(Pi.Ai.Utils.Retry.IsRetryableAssistantError(failed));
    }

    [Fact]
    public void SchemaKeywordRejection_IsRecognizedAsStrictRejection()
    {
        const string body = """{"type":"error","error":{"type":"invalid_request_error","message":"tools.x.input_schema: property 'x-order' is not supported, because it is not a JSON Schema keyword."}}""";
        var error = new Pi.Ai.Utils.ProviderHttpException(400, body);
        Assert.Equal("strict_tool_schema_unsupported",
            Pi.Ai.Api.AnthropicMessages.StrictToolRejectionReasonOf(error));
        Assert.True(Pi.Ai.Api.AnthropicMessages.IsStrictToolLimitRejection(error));
    }
}
