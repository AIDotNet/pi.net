using Pi.Ai.Types;
using Pi.CodingAgent.Core;
using Pi.CodingAgent.Core.Extensions;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 1.8.0：pi.appendUsage() 让扩展记录不随消息携带的模型用量。</summary>
public class AppendUsageExtensionTests
{
    [Fact]
    public void AppendUsageCreatesUsageEntry()
    {
        var manager = SessionManager.InMemory();
        var usage = manager.AppendUsage("subagent", "openai", "gpt-6", new Usage(10, 5, 2, 1), "child");
        Assert.Equal("subagent", usage.Kind);
        Assert.Equal("openai", usage.Provider);
        Assert.Equal("gpt-6", usage.Model);
        Assert.Equal(10, usage.Usage.Input);
        Assert.Equal("child", usage.Note);
    }
}
