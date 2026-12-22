using Pi.Ai.Models;
using Pi.Ai.Providers;
using Pi.Ai.Utils;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>ModelCatalog 加载与 flatten 测试。</summary>
public class ModelCatalogTests
{
    [Fact]
    public void LoadsFromEmbeddedResources()
    {
        var openai = ModelCatalog.LoadFromResource("openai");
        Assert.Equal("openai", openai.Provider);

        // flatten：跨 api 分组按模型 id 索引。目录由上游 catalog/generate.ts 导出
        // （见 tools/catalog-export.mjs）。
        var gpt55 = openai.ChatModels["gpt-5.5"];
        Assert.Equal("openai-responses", gpt55.Api);
        Assert.Equal("https://api.openai.com/v1", gpt55.BaseUrl);
        Assert.True(gpt55.Reasoning);
        Assert.Equal(272000, gpt55.ContextWindow);

        // chat 是缺省类型（JSON 无 type 字段）。
        Assert.Equal(ModelType.Chat, gpt55.Type);
        // 未发布批补入 GPT-6.2 Astra/Sol → 46；1.6.1 移除退役的 gpt-5-chat-latest → 45；
        // 1.10.0 补入 GPT-6.3 Astra → 46。
        Assert.Equal(46, openai.ChatModels.Count);
        Assert.Empty(openai.ImageModels);
        // openai-decisions 的分类模型落在独立桶里。
        Assert.Equal("openai-decisions", Assert.Single(openai.ClassifierModels.Values).Api);
    }

    /// <summary>43 份随包目录都必须能解析出模型，且 provider 键与文件名一致。</summary>
    [Fact]
    public void EveryEmbeddedCatalogParses()
    {
        var providers = Pi.Ai.Providers.All.GetBuiltinProviders();
        Assert.Equal(43, providers.Count);

        var empty = new List<string>();
        var total = 0;
        foreach (var provider in providers)
        {
            var catalog = ModelCatalog.LoadFromResource(provider);
            Assert.Equal(provider, catalog.Provider);
            var count = catalog.ChatModels.Count + catalog.ImageModels.Count + catalog.ClassifierModels.Count;
            total += count;
            if (count == 0) empty.Add(provider);
        }

        Assert.Empty(empty);
        // 上游 v1.4.0 的 42 份数据 flatten 后按 id 去重 1713 个条目；1.4.4 补入
        // GPT-6.1 Terra（openai / openai-codex / azure 三条），总计 1716。
        // 1.5.0 批重新导出后为 1718。1.5.2 补入 qwen-token-plan-individual-cn（10 条）、
        // qwen-token-plan-individual 的 glm-5.3、anthropic 的 claude-fable-5-2，共 +12 → 1730。
        // 未发布批：GPT-6.2 Astra/Sol 在 openai/azure/openai-codex 各 2 条（+6）、
        // Qwen Token Plan Team 去掉 2 个 deprecated（-4）并补 qwen4-max-preview（+2）、
        // Individual 补 deepseek-v4.1-flash/1017 与 qwen4-max-preview（+6）→ 1740。
        // v1.9.0 审计补漏：Ant Ling 退役 Ling/Ring 2.6（-3）与 Together 弃用模型（-2）。
        // 1.10.0 补入 GPT-6.3 Astra（openai/azure/openai-codex 三条）→ 1748；
        // 并按上游 v1.10.0 退役 radius.json 的 chat:balanced 虚拟模型（-1）→ 1747。
        // 1.11.0 补入 Claude Opus/Sonnet 5.6、Gemini Helium（+3）→ 1750。
        Assert.Equal(1750, total);
    }

    /// <summary>
    /// 目录数据的关键字段必须齐全。上一批只断言了「能解析」，但字段名拼错（如 <c>contextwindow</c>）
    /// 会静默解析成 0 / 空串而不报错——那条断言抓不到。
    /// </summary>
    [Fact]
    public void EveryChatModelKeepsItsCoreFields()
    {
        var incomplete = new List<string>();
        var total = 0;
        foreach (var provider in Pi.Ai.Providers.All.GetBuiltinProviders())
        {
            foreach (var model in ModelCatalog.LoadFromResource(provider).ChatModels.Values)
            {
                total++;
                // baseUrl 不在此列：azure 的端点由部署名决定，目录里本就没有。
                if (model.Api.Length == 0
                    || model.Name.Length == 0
                    || model.Input.Count == 0
                    || model.Cost is null
                    || model.ContextWindow == 0)
                {
                    incomplete.Add($"{provider}/{model.Id}");
                }
            }
        }

        Assert.Empty(incomplete);
        // chat 桶 1602 → 1598：openrouter 的 openai-completions 组净减 16（+10 / -26），
        // 其余 provider 净增 12。总量反而涨了 2——image / classifier 桶加得更多。
        // 1.5.2 新增 12 个 chat 模型 → 1610；未发布批 +10 → 1620。
        // v1.9.0 审计补漏同上（-5 chat 条目）；1.10.0 GPT-6.3 Astra +3 → 1615；
        // 退役 radius.json 的 chat:balanced 虚拟模型（-1）→ 1614。
        // 1.11.0 Claude Opus/Sonnet 5.6 两条（google-ai-ultra 不在内建 provider 列表）→ 1616。
        Assert.Equal(1616, total);
    }

    /// <summary>
    /// 上游 1.5.1 #7961：TEMPERATURE_UNSUPPORTED 从 "sonnet-5-5" 收宽为 "sonnet-5"，
    /// 所有 Claude Sonnet 5（含 5.5 与 :batch 变体）的模型都不支持 temperature。
    /// </summary>
    [Fact]
    public void ClaudeSonnet5ModelsDoNotSupportTemperature()
    {
        var checkedCount = 0;
        foreach (var provider in Pi.Ai.Providers.All.GetBuiltinProviders())
        {
            foreach (var (id, model) in ModelCatalog.LoadFromResource(provider).ChatModels)
            {
                var lowered = id.ToLowerInvariant();
                if (!lowered.Contains("sonnet-5", StringComparison.Ordinal)
                    && !lowered.Contains("sonnet.5", StringComparison.Ordinal)) continue;
                Assert.NotNull(model.Compat);
                Assert.Equal(false, model.Compat!.Bool("supportsTemperature"));
                checkedCount++;
            }
        }
        Assert.True(checkedCount > 0, "没有命中任何 sonnet-5 模型，目录数据结构可能已变化");
    }

    /// <summary>
    /// 上游 1.5.1 #11742 / #11948：Azure GPT-6 用 Foundry 的 1.05M 上下文，并保留长上下文价档。
    /// </summary>
    [Fact]
    public void AzureGptSixModelsUseFoundryWindowAndLongContextTier()
    {
        var azure = ModelCatalog.LoadFromResource("azure");
        foreach (var id in new[] { "gpt-6-astra", "gpt-6-luna", "gpt-6-sol", "gpt-6.1-sol", "gpt-6.1-terra" })
        {
            var model = azure.ChatModels[id];
            Assert.Equal(1050000, model.ContextWindow);
            Assert.NotNull(model.Cost);
            Assert.True(model.Cost!.Tiers is { Count: > 0 }, $"{id} 缺长上下文价档");
        }
    }

    /// <summary>上游 1.5.1：新增 provider / 模型 / allowlist / 默认模型切换逐项可查。</summary>
    [Fact]
    public void Version152CatalogAdditionsArePresent()
    {
        // #7989：CN 端点上的 Individual provider，模型来自 cn 目录 ∩ Individual allowlist。
        var individualCn = ModelCatalog.LoadFromResource("qwen-token-plan-individual-cn");
        // 未发布批把 Individual 扩到 13 条（deepseek-v4.1-flash/1017 + qwen4-max）。
        Assert.Equal(13, individualCn.ChatModels.Count);
        Assert.Equal("qwen-token-plan-individual-cn", individualCn.Provider);
        Assert.All(individualCn.ChatModels.Values, m => Assert.Equal("qwen-token-plan-individual-cn", m.Provider));
        Assert.Contains("qwen3.8-max", individualCn.ChatModels.Keys);
        Assert.Contains("glm-5.3", individualCn.ChatModels.Keys);

        // #11658：GLM 5.3 加入 Individual allowlist。
        var individual = ModelCatalog.LoadFromResource("qwen-token-plan-individual");
        Assert.Contains("glm-5.3", individual.ChatModels.Keys);

        // 1.5.1 内联新增 Claude Fable 5.2；finalize 规则带来 mid-convo effort 与 fallback。
        var anthropic = ModelCatalog.LoadFromResource("anthropic");
        var fable = anthropic.ChatModels["claude-fable-5-2"];
        Assert.Equal(1000000, fable.ContextWindow);
        Assert.Equal(8, fable.Cost!.Input);
        Assert.True(fable.Compat!.Bool("supportsMidConvoEffort"));
        Assert.True(fable.Compat!.Bool("supportsMidConvoSystemMessages"));
    }

    /// <summary>未发布批：GPT-6.2 双模型、Qwen Token Plan 网关/清单、Copilot strict 兼容位。</summary>
    [Fact]
    public void UnreleasedCatalogAdditionsArePresent()
    {
        // e56d35ce5 + cead615b4：GPT-6.2 Astra/Sol，Sol 为三家默认模型。
        var openai = ModelCatalog.LoadFromResource("openai");
        var sol = openai.ChatModels["gpt-6.2-sol"];
        Assert.Equal("GPT-6.2 Sol", sol.Name);
        Assert.Equal(2, sol.Cost!.Input);
        Assert.Equal(10, sol.Cost.Output);
        Assert.Equal(272000, sol.ContextWindow);
        Assert.Null(sol.ThinkingLevelMap!["off"]);
        Assert.Null(sol.ThinkingLevelMap["minimal"]);
        Assert.True(sol.Compat!.Bool("supportsToolSearch"));
        Assert.True(sol.Compat!.Bool("supportsMidConvoEffort"));
        var astra = openai.ChatModels["gpt-6.2-astra"];
        Assert.Equal(8, astra.Cost!.Input);
        Assert.Equal(40, astra.Cost.Output);
        Assert.True(astra.Cost.Tiers is { Count: 1 });
        Assert.Equal(16, astra.Cost.Tiers![0].Input);

        // Azure 用 Foundry 的 1.05M 窗口；Codex 用 /models 的默认值（Sol 500K、Astra 272K）。
        Assert.Equal(1050000, ModelCatalog.LoadFromResource("azure").ChatModels["gpt-6.2-sol"].ContextWindow);
        var codex = ModelCatalog.LoadFromResource("openai-codex");
        Assert.Equal(500000, codex.ChatModels["gpt-6.2-sol"].ContextWindow);
        Assert.Equal(272000, codex.ChatModels["gpt-6.2-astra"].ContextWindow);
        Assert.True(codex.ChatModels["gpt-6.2-sol"].Compat!.Bool("supportsAdditionalTools"));

        // fcc33744b：GPT-6 家族的档位改走 configuration_update。目录必须带标志，
        // 否则 GetConfigurationUpdateEffort 恒为 null，修复形同虚设（Codex 曾缺这一条）。
        foreach (var id in new[]
                 {
                     "gpt-6-astra", "gpt-6-sol", "gpt-6-luna",
                     "gpt-6.1-sol", "gpt-6.1-terra", "gpt-6.2-astra", "gpt-6.2-sol",
                 })
        {
            Assert.True(openai.ChatModels[id].Compat!.Bool("supportsMidConvoEffort"), id);
            Assert.True(codex.ChatModels[id].Compat!.Bool("supportsMidConvoEffort"), id);
        }

        // 12112：四个 Token Plan provider 迁到新网关；Team 清单 20 条（含 qwen4-max-preview）。
        var team = ModelCatalog.LoadFromResource("qwen-token-plan");
        Assert.Equal(20, team.ChatModels.Count);
        Assert.All(team.ChatModels.Values, m =>
            Assert.Equal("https://token-plan.maas.qwencloudapi.com/compatible-mode/v1", m.BaseUrl));
        Assert.Contains("qwen4-max-preview", team.ChatModels.Keys);
        Assert.DoesNotContain("deepseek-v3.2", team.ChatModels.Keys);
        Assert.DoesNotContain("deepseek-v4-flash", team.ChatModels.Keys);
        var teamCn = ModelCatalog.LoadFromResource("qwen-token-plan-cn");
        Assert.Equal(20, teamCn.ChatModels.Count);
        Assert.All(teamCn.ChatModels.Values, m =>
            Assert.Equal("https://token-plan.maas.qianwenaiapi.com/compatible-mode/v1", m.BaseUrl));

        // 12313：Individual 的 allowlist 补 qwen4-max-preview（1M / 393216，effort 低中高）。
        var individual = ModelCatalog.LoadFromResource("qwen-token-plan-individual");
        Assert.Equal(13, individual.ChatModels.Count);
        var preview = individual.ChatModels["qwen4-max"];
        Assert.Equal(1000000, preview.ContextWindow);
        Assert.Equal(393216, preview.MaxTokens);
        Assert.Equal(new[] { "text", "image" }, preview.Input);
        Assert.Equal("low", preview.ThinkingLevelMap!["low"]);
        Assert.Equal("medium", preview.ThinkingLevelMap["medium"]);
        Assert.Equal("xhigh", preview.ThinkingLevelMap["xhigh"]);
        Assert.Null(preview.ThinkingLevelMap["high"]);
        Assert.Contains("deepseek-v4.1-flash", individual.ChatModels.Keys);
        Assert.Contains("deepseek-v4.1-flash-1017", individual.ChatModels.Keys);

        // 12329 / 12332 / 12110：Copilot Responses 发 strict:false、Claude 支持 strict 工具、
        // completions 的 Gemini/Kimi 发 reasoning_effort。
        var copilot = ModelCatalog.LoadFromResource("github-copilot");
        Assert.All(copilot.ChatModels.Values.Where(m => m.Api == "openai-responses"),
            m => Assert.True(m.Compat!.Bool("supportsStrictMode")));
        Assert.All(copilot.ChatModels.Values.Where(m => m.Api == "anthropic-messages"),
            m => Assert.True(m.Compat!.Bool("supportsStrictTools")));
        Assert.All(copilot.ChatModels.Values.Where(m => m.Api == "openai-completions"),
            m => Assert.True(m.Compat!.Bool("supportsReasoningEffort")));

        // 0a25dd15e：Together 的 Kimi K3 采用上游 1M 输出上限。
        Assert.Equal(1048576, ModelCatalog.LoadFromResource("together").ChatModels["moonshotai/Kimi-K3"].MaxTokens);
    }

    [Fact]
    public void CrossApiFlattenAndFind()
    {
        var openai = ModelCatalog.LoadFromResource("openai");
        // gpt-5 在 openai-responses 分组，flatten 后与 completions 同表。
        var gpt5 = openai.ChatModels["gpt-5"];
        Assert.Equal("openai-responses", gpt5.Api);
        Assert.True(gpt5.Reasoning);
        Assert.Equal(400000, gpt5.ContextWindow);

        Assert.NotNull(openai.Find("o3"));
        Assert.Null(openai.Find("nonexistent"));
    }

    [Fact]
    public void AnthropicAndDeepseekCatalogs()
    {
        var anthropic = ModelCatalog.LoadFromResource("anthropic");
        var sonnet = anthropic.ChatModels["claude-sonnet-4-5"];
        Assert.Equal("anthropic-messages", sonnet.Api);
        Assert.True(sonnet.Reasoning);
        Assert.Equal(200000, sonnet.ContextWindow);
        Assert.Equal("anthropic", sonnet.Provider);

        var deepseek = ModelCatalog.LoadFromResource("deepseek");
        Assert.Equal(2, deepseek.ChatModels.Count);
        Assert.True(deepseek.ChatModels["deepseek-v4-pro"].Reasoning);
    }

    [Fact]
    public void TypeDispatchAndExtraPreserved()
    {
        var parsed = System.Text.Json.Nodes.JsonNode.Parse(
            """
            {
              "openai-completions": {
                "chat:m1": {"id":"m1","name":"M1","api":"openai-completions","provider":"p","baseUrl":"https://x","input":["text"],"contextWindow":1000,"maxTokens":100,"custom":"kept"},
                "image:d1": {"id":"d1","name":"D1","api":"openai-completions","provider":"p","baseUrl":"https://x","input":["text"],"type":"image","output":["image"]},
                "classifier:c1": {"id":"c1","name":"C1","api":"openai-completions","provider":"p","baseUrl":"https://x","input":["text"],"type":"classifier"}
              }
            }
            """);
        var groups = Assert.IsType<System.Text.Json.Nodes.JsonObject>(parsed);
        var catalog = ModelCatalog.Load("p", groups);
        Assert.Single(catalog.ChatModels);
        Assert.Single(catalog.ImageModels);
        Assert.Single(catalog.ClassifierModels);
        // 未识别字段保留。
        Assert.Equal("kept", catalog.ChatModels["m1"].Extra!["custom"]!.GetValue<string>());
    }

    [Fact]
    public void InputLimitsParsed()
    {
        var parsed = System.Text.Json.Nodes.JsonNode.Parse(
            """
            {
              "openai-completions": {
                "chat:m1": {
                  "id":"m1","name":"M1","api":"openai-completions","provider":"p","baseUrl":"https://x",
                  "input":["text","image"],
                  "inputLimits": {
                    "maxRequestBytes": 20971520,
                    "images": {
                      "resize": {"maxWidth": 1234, "maxHeight": 1000, "maxBytes": 500000, "jpegQuality": 70},
                      "maxPerMessage": 5,
                      "maxPerRequest": 8
                    }
                  }
                }
              }
            }
            """);
        var groups = Assert.IsType<System.Text.Json.Nodes.JsonObject>(parsed);
        var catalog = ModelCatalog.Load("p", groups);

        var model = catalog.ChatModels["m1"];
        Assert.NotNull(model.InputLimits);
        Assert.Equal(20971520, model.InputLimits.MaxRequestBytes);

        var images = model.InputLimits.Images;
        Assert.NotNull(images);
        Assert.Equal(5, images.MaxPerMessage);
        Assert.Equal(8, images.MaxPerRequest);

        var resize = images.Resize;
        Assert.NotNull(resize);
        Assert.Equal(1234, resize.MaxWidth);
        Assert.Equal(1000, resize.MaxHeight);
        Assert.Equal(500000, resize.MaxBytes);
        Assert.Equal(70, resize.JpegQuality);

        // inputLimits 已被消费，不再落 Extra。
        Assert.Null(model.Extra);
    }

    /// <summary>上游 1.6.1 #12321：Gemini 3+ 在 google/google-vertex 下声明 strict 工具支持。</summary>
    [Fact]
    public void Gemini3PlusDeclaresStrictTools()
    {
        foreach (var provider in new[] { "google", "google-vertex" })
        {
            var gemini = All.GetBuiltinModel(provider, "gemini-4-argon");
            Assert.NotNull(gemini);
            Assert.True(gemini.Compat?["supportsStrictMode"]?.GetValue<bool>());
            // 上游 1.11.0：目录为每个 Gemini/Vertex 模型显式写入 compat 旗标，旧模型为 false。
            var older = All.GetBuiltinModel(provider, "gemini-2.5-flash");
            Assert.False(older?.Compat?["supportsStrictMode"]?.GetValue<bool>());
            Assert.Equal("budget", older?.Compat?["thinkingConfig"]?.GetValue<string>());
            Assert.False(older?.Compat?["requiresToolCallId"]?.GetValue<bool>());
        }
    }

    /// <summary>上游 1.6.1 / 1.7.0 / 1.8.0：目录退役模型移除与默认模型更新。</summary>
    [Fact]
    public void RetiredModelsAreGoneAndDefaultsUpdated()
    {
        Assert.Null(All.GetBuiltinModel("mistral", "devstral-medium-latest"));
        Assert.Null(All.GetBuiltinModel("mistral", "mistral-medium-3.5"));
        Assert.Null(All.GetBuiltinModel("openai", "gpt-5-chat-latest"));
        Assert.Null(All.GetBuiltinModel("azure", "gpt-5-chat-latest"));
        Assert.Null(All.GetBuiltinModel("groq", "llama-3.1-8b-instant"));
        Assert.Null(All.GetBuiltinModel("groq", "llama-3.3-70b-versatile"));
        Assert.Null(All.GetBuiltinModel("groq", "qwen/qwen3.6-27b"));

        Assert.NotNull(All.GetBuiltinModel("mistral", "mistral-medium-latest"));
        Assert.NotNull(All.GetBuiltinModel("google", "vendor-gemini-4-argon"));
        Assert.NotNull(All.GetBuiltinModel("qwen-token-plan-individual", "qwen4-max"));
        Assert.Null(All.GetBuiltinModel("qwen-token-plan-individual", "qwen4-max-preview"));
        Assert.NotNull(All.GetBuiltinModel("cloudflare-workers-ai", "@cf/zai-org/glm-5.3"));
        Assert.NotNull(All.GetBuiltinModel("cloudflare-ai-gateway", "workers-ai/@cf/zai-org/glm-5.3"));
        Assert.NotNull(All.GetBuiltinModel("ant-ling", "Ling-3.1-flash"));
    }

    /// <summary>上游 1.6.1 / 1.8.0：各 provider 的决策模型进入静态目录。</summary>
    [Fact]
    public void DecisionModelsAreCatalogued()
    {
        Assert.NotNull(All.GetBuiltinClassifierModel("github-copilot", "gpt-6-luna-decisions"));
        foreach (var id in new[] { "jev-1.14", "gemini-decision-1", "gpt-6-luna-decision" })
        {
            Assert.NotNull(All.GetBuiltinClassifierModel("opencode", id));
            Assert.NotNull(All.GetBuiltinClassifierModel("opencode-go", id));
        }
        foreach (var id in new[] { "bison-1", "groundhog-1", "elephant-1", "mammoth-1", "joey-1" })
            Assert.NotNull(All.GetBuiltinClassifierModel("baseten", id));
    }

    /// <summary>上游 1.9.0 #12926：可选 rank/label 解析进强类型模型，并原样回写线格式；缺省不改变既有行为。</summary>
    [Fact]
    public void RankAndLabelRoundTrip()
    {
        var parsed = System.Text.Json.Nodes.JsonNode.Parse(
            """
            {
              "openai-completions": {
                "chat:m1": {"id":"m1","name":"M1","api":"openai-completions","provider":"p","baseUrl":"https://x","input":["text"],"rank":2,"label":"hf cache · draft for preset"}
              }
            }
            """);
        var groups = Assert.IsType<System.Text.Json.Nodes.JsonObject>(parsed);
        var catalog = ModelCatalog.Load("p", groups);
        var model = catalog.ChatModels["m1"];
        Assert.Equal(2, model.Rank);
        Assert.Equal("hf cache · draft for preset", model.Label);
        Assert.False(model.Extra?.ContainsKey("rank") ?? false);
        Assert.False(model.Extra?.ContainsKey("label") ?? false);

        var json = Pi.Ai.Models.ModelSpecJson.ToJsonObject(model);
        Assert.Equal(2, json["rank"]?.GetValue<int>());
        Assert.Equal("hf cache · draft for preset", json["label"]?.GetValue<string>());
    }

    [Fact]
    public void RankAndLabelDefaultToZeroAndNull()
    {
        var parsed = System.Text.Json.Nodes.JsonNode.Parse(
            """
            {"openai-completions":{"chat:m1":{"id":"m1","name":"M1","api":"openai-completions","provider":"p","baseUrl":"https://x","input":["text"]}}}
            """);
        var catalog = ModelCatalog.Load("p", Assert.IsType<System.Text.Json.Nodes.JsonObject>(parsed));
        var model = catalog.ChatModels["m1"];
        Assert.Equal(0, model.Rank);
        Assert.Null(model.Label);
        Assert.Null(Pi.Ai.Models.ModelSpecJson.ToJsonObject(model)["rank"]);
    }

    [Fact]
    public void InputLimitsAbsentYieldsNull()
    {
        var parsed = System.Text.Json.Nodes.JsonNode.Parse(
            """
            {
              "openai-completions": {
                "chat:m1": {"id":"m1","name":"M1","api":"openai-completions","provider":"p","baseUrl":"https://x","input":["text"]}
              }
            }
            """);
        var groups = Assert.IsType<System.Text.Json.Nodes.JsonObject>(parsed);
        var catalog = ModelCatalog.Load("p", groups);
        Assert.Null(catalog.ChatModels["m1"].InputLimits);
    }

    /// <summary>v1.9.0 审计补漏：目录数据驱动的 6 项 published 变更必须真正落到静态目录。</summary>
    [Fact]
    public void V190CatalogDrivenFixesAreApplied()
    {
        // #12653 Groq 不对工具调用做约束解码 → 不发 strict schema。
        var groq = All.GetBuiltinModel("groq", "openai/gpt-oss-120b");
        Assert.NotNull(groq);
        Assert.False(groq.Compat?.Bool("supportsStrictMode"));

        // #12658 Flash 就地保留 system 消息，V4 Pro 不保留（旧目录把 flag 放反）。
        Assert.True(All.GetBuiltinModel("deepseek", "deepseek-flash")?.Compat?.Bool("supportsMidConvoSystemMessages"));
        Assert.False(All.GetBuiltinModel("deepseek", "deepseek-v4-pro")?.Compat?.Bool("supportsMidConvoSystemMessages") ?? false);

        // #12552 Individual 的 CN 端点共用 allowlist：退役的 preview 必须换成 GA。
        Assert.NotNull(All.GetBuiltinModel("qwen-token-plan-individual-cn", "qwen4-max"));
        Assert.Null(All.GetBuiltinModel("qwen-token-plan-individual-cn", "qwen4-max-preview"));

        // Together 已弃用的两个模型（连 reasoning-effort 覆盖一起）从目录消失。
        Assert.Null(All.GetBuiltinModel("together", "openai/gpt-oss-120b"));
        Assert.Null(All.GetBuiltinModel("together", "deepseek-ai/DeepSeek-V4-Pro-0813"));

        // #12201 Ant Ling 退役 Ling/Ring 2.6，改用 deepseek thinking 形态。
        Assert.Null(All.GetBuiltinModel("ant-ling", "Ling-2.6-flash"));
        Assert.Null(All.GetBuiltinModel("ant-ling", "Ring-2.6-1T"));
        Assert.Equal("deepseek",
            All.GetBuiltinModel("ant-ling", "Ling-3.1-flash")?.Compat?.Str("thinkingFormat"));

        // #12489 Claude Opus/Sonnet 5.5 不接受 thinking off，各宿主目录都要有显式 null。
        foreach (var (provider, id) in new[]
                 {
                     ("github-copilot", "claude-sonnet-5.5"),
                     ("cloudflare-ai-gateway", "claude-sonnet-5-5"),
                     ("vercel-ai-gateway", "anthropic/claude-opus-5.5"),
                     ("amazon-bedrock", "us.anthropic.claude-opus-5-5"),
                 })
        {
            var model = All.GetBuiltinModel(provider, id);
            Assert.NotNull(model);
            Assert.True(model.ThinkingLevelMap?.Has("off"));
            Assert.Null(model.ThinkingLevelMap?["off"]);
        }

        // #12484 OpenCode Zen 的 Jev 1.13 支持图片、64K 上下文。
        var jev = ModelCatalog.LoadFromResource("opencode").ClassifierModels["jev-1.13"];
        Assert.Contains("image", jev.Input);
        Assert.Equal(65536, jev.ContextWindow);

        // #12194 Workers AI 指定模型需要非空 assistant content。
        Assert.True(All.GetBuiltinModel("cloudflare-workers-ai", "@cf/openai/gpt-oss-120b")
            ?.Compat?.Bool("requiresNonNullAssistantContent"));

        // #12551 Bedrock GLM 5.3 带 models.dev 的 effort 映射，走扁平 reasoning_effort。
        Assert.Equal("high", All.GetBuiltinModel("amazon-bedrock", "global.zai.glm-5.3")
            ?.ThinkingLevelMap?["high"]);

        // #12316 Copilot Claude：mid-convo effort/tool 变化 + 缓存生命周期。
        var claude = All.GetBuiltinModel("github-copilot", "claude-opus-5.5");
        Assert.NotNull(claude);
        Assert.True(claude.Compat?.Bool("supportsMidConvoEffort"));
        Assert.True(claude.Compat?.Bool("supportsMidConvoToolChanges"));
        var cache = Assert.IsType<System.Text.Json.Nodes.JsonObject>(claude.Extra?["promptCache"]);
        Assert.Equal(300, cache["short"]?.GetValue<int>());
        Assert.Equal(3600, cache["long"]?.GetValue<int>());

        // #12316 Copilot GPT-6：configuration_update 保缓存；指定模型接受 mid-convo 文本。
        Assert.True(All.GetBuiltinModel("github-copilot", "gpt-6-luna")?.Compat?.Bool("supportsMidConvoEffort"));
        Assert.True(All.GetBuiltinModel("github-copilot", "gpt-5.3-codex")?.Compat?.Bool("supportsMidConvoSystemMessages"));
    }
}
