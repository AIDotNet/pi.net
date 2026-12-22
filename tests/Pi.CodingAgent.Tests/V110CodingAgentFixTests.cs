using Pi.Agent.Types;
using Pi.Ai.Types;
using Pi.CodingAgent.Core;
using Pi.CodingAgent.Core.Extensions;
using Pi.CodingAgent.Core.Tools;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>
/// 上游 v1.10.0 的 coding-agent 叶子修复：
/// - #13024 cache miss 按实际服务模型（responseModel）比较；
/// - radius 默认模型改为 deepseek-v4.1-flash；
/// - #13027 FileMutationQueue 与 ExtensionLoader 经 CanonicalizePath / GetResourcePathKey 去重。
/// </summary>
public class V110CodingAgentFixTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pi-v110-fix-" + Guid.NewGuid().ToString("N"));

    public V110CodingAgentFixTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static SessionMessageEntry Entry(AssistantMessage message) => new()
    {
        Id = "x",
        ParentId = null,
        Timestamp = "",
        Message = message,
    };

    private static AssistantMessage Assistant(
        string model, string? responseModel, long cacheRead, long input, long cacheWrite, long timestamp)
        => new(
            Content: [],
            StopReason: StopReason.Stop,
            UsageStats: new Usage(input, 10, cacheRead, cacheWrite)
            {
                TotalTokens = 0,
                Cost = UsageCost.Zero,
            },
            Model: model,
            Api: "anthropic-messages",
            Provider: "test",
            Timestamp: timestamp)
        {
            ResponseModel = responseModel,
        };

    [Fact]
    public void CacheMiss_ComparesServedModelIdNotConfiguredId()
    {
        // 上一回合缓存预热记录的是服务返回的模型 ID（claude-opus-5-5），
        // 本回合配置的 ID 写法不同（claude-opus-5.5），不应误报「切模型」。
        var warm = Assistant("configured-a", "served-a", cacheRead: 0, input: 0, cacheWrite: 100_000, timestamp: 0);
        var miss = Assistant("configured-b", "served-a", cacheRead: 0, input: 110_000, cacheWrite: 0, timestamp: 60_000);
        var misses = CacheStats.CollectCacheMisses([Entry(warm), Entry(miss)], new PriceSource());
        var found = Assert.Single(misses);
        Assert.False(found.Value.ModelChanged);
    }

    [Fact]
    public void CacheMiss_StillDetectsRealModelSwitch()
    {
        var warm = Assistant("configured-a", "served-a", cacheRead: 0, input: 0, cacheWrite: 100_000, timestamp: 0);
        var miss = Assistant("configured-b", "served-b", cacheRead: 0, input: 110_000, cacheWrite: 0, timestamp: 60_000);
        var misses = CacheStats.CollectCacheMisses([Entry(warm), Entry(miss)], new PriceSource());
        Assert.True(Assert.Single(misses).Value.ModelChanged);
    }

    [Fact]
    public void RadiusDefaultModel_IsDeepSeekV41Flash()
    {
        Assert.Equal("deepseek-v4.1-flash",
            Assert.Single(ModelResolver.DefaultModelPerProvider, pair => pair.Key == "radius").Value);
    }

    [Fact]
    public async Task FileMutationQueue_SerializesSymlinkAndAncestorAliases()
    {
        var realDir = Path.Combine(_root, "real");
        var linkDir = Path.Combine(_root, "link");
        Directory.CreateDirectory(realDir);
        try
        {
            Directory.CreateSymbolicLink(linkDir, realDir);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Symlink creation requires developer mode or elevated privileges on Windows.");
        }

        // Case 1: existing file reached via symlinked parent directory.
        var realFile = Path.Combine(realDir, "existing.txt");
        var linkFile = Path.Combine(linkDir, "existing.txt");
        await File.WriteAllTextAsync(realFile, "init");
        await AssertSerializedAsync(realFile, linkFile);

        // Case 2: not-yet-created file reached via symlinked parent directory.
        var realNew = Path.Combine(realDir, "future.txt");
        var linkNew = Path.Combine(linkDir, "future.txt");
        await AssertSerializedAsync(realNew, linkNew);
    }

    private static async Task AssertSerializedAsync(string pathA, string pathB)
    {
        var events = new List<string>();
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = FileMutationQueue.WithFileMutationQueueAsync(pathA, async () =>
        {
            lock (events) events.Add("a:start");
            firstEntered.SetResult();
            await releaseFirst.Task;
            lock (events) events.Add("a:end");
            return 1;
        });

        await firstEntered.Task;
        var t2 = FileMutationQueue.WithFileMutationQueueAsync(pathB, () =>
        {
            lock (events) events.Add("b:start");
            lock (events) events.Add("b:end");
            return Task.FromResult(2);
        });

        await Task.Delay(50);
        releaseFirst.SetResult();
        await Task.WhenAll(t1, t2);

        Assert.Equal(["a:start", "a:end", "b:start", "b:end"], events);
    }

    [Fact]
    public async Task ExtensionLoader_DeduplicatesSymlinkedExtensionPaths()
    {
        var cwd = Path.Combine(_root, "proj");
        var agentDir = Path.Combine(_root, "agent");
        var extDir = Path.Combine(_root, "ext");
        Directory.CreateDirectory(cwd);
        Directory.CreateDirectory(agentDir);
        Directory.CreateDirectory(extDir);

        var realExt = Path.Combine(extDir, "demo.ts");
        await File.WriteAllTextAsync(realExt, "export default function() {}");

        var linkExt = Path.Combine(_root, "demo-link.ts");
        try
        {
            File.CreateSymbolicLink(linkExt, realExt);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            Assert.Skip("Symlink creation requires developer mode or elevated privileges on Windows.");
        }

        var loaded = new List<string>();
        var loader = new RecordingLoader(loaded);
        await ExtensionLoader.DiscoverAndLoadExtensions(
            [realExt, linkExt], cwd, agentDir, moduleLoader: loader);

        Assert.Single(loaded);
    }

    private sealed class PriceSource : CacheStats.IModelPriceSource
    {
        public CacheStats.ModelPriceQuote? GetModel(string provider, string modelId)
            => new() { Cost = new CacheStats.ModelPriceQuoteCost { CacheRead = 0 } };
    }

    private sealed class RecordingLoader(List<string> loaded) : IExtensionModuleLoader
    {
        public ValueTask<ExtensionFactory?> LoadAsync(string resolvedPath, CancellationToken cancellationToken = default)
        {
            loaded.Add(resolvedPath);
            ExtensionFactory factory = _ => Task.CompletedTask;
            return ValueTask.FromResult<ExtensionFactory?>(factory);
        }
    }
}
