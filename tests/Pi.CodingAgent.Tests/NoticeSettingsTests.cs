using System.Text.Json.Nodes;
using Pi.CodingAgent.Core;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 1.6.1：一类 transcript 提示一个开关；旧 showCacheMissNotices 迁移到全部四项。</summary>
public class NoticeSettingsTests
{
    [Fact]
    public void LegacyFlagMigratesToAllFourNotices()
    {
        var manager = SettingsManager.InMemory(new Settings
        {
            ShowCacheMissNotices = true,
        });
        var notices = manager.GetNotices();
        Assert.True(notices.CacheMisses);
        Assert.True(notices.CacheWarming);
        Assert.True(notices.CompactionCosts);
        Assert.True(notices.ReasoningDrops);
    }

    [Fact]
    public void NoticesCanBeConfiguredIndependently()
    {
        var manager = SettingsManager.InMemory(new Settings
        {
            Notices = new JsonObject { ["cacheWarming"] = true },
        });
        var notices = manager.GetNotices();
        Assert.False(notices.CacheMisses);
        Assert.True(notices.CacheWarming);
        Assert.False(notices.CompactionCosts);
        Assert.False(notices.ReasoningDrops);
    }
}
