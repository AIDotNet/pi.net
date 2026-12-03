using Pi.Ai.Api;
using Pi.Ai.Auth;
using Pi.Ai.Models;
using Pi.Ai.Types;

namespace Pi.Ai.Providers;

/// <summary>
/// OpenCode Go provider。对应 TS <c>providers/opencode-go.ts</c> 的
/// <c>opencodeGoProvider()</c>。
/// </summary>
public static class OpenCodeGo
{
    public static IProvider Provider() => ProviderFactory.Create(new CreateProviderOptions
    {
        Id = "opencode-go",
        Name = "OpenCode Go",
        Auth = new ProviderAuth { ApiKey = new EnvApiKeyAuth("OpenCode API key", ["OPENCODE_API_KEY"]) },
        Models = BuiltinCatalog.All("opencode-go"),
        ApiByApi = new Dictionary<string, ProviderStreams>
        {
            ["anthropic-messages"] = OpenCodeHeaders.WithOpenCodeSessionHeader(LazyApis.AnthropicMessagesApi()),
            ["google-generative-ai"] = OpenCodeHeaders.WithOpenCodeSessionHeader(LazyApis.GoogleGenerativeAiApi()),
            ["openai-completions"] = OpenCodeHeaders.WithOpenCodeSessionHeader(LazyApis.OpenAiCompletionsApi()),
            ["openai-responses"] = OpenCodeHeaders.WithOpenCodeSessionHeader(LazyApis.OpenAiResponsesApi()),
        },
        // OpenCode Go 在 /inference/go/systemone/v1/systemone 提供 System One（v1.8.0 决策模型）。
        Classifiers = new Dictionary<string, ProviderClassifier>
        {
            ["typesafe-system-one"] = LazyApis.TypesafeSystemOneApi(),
        },
    });
}
