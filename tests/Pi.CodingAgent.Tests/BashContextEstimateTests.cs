using Pi.Ai.Types;
using Pi.CodingAgent.Core;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>上游 1.7.0 #12513：!! 命令的输出既不进 LLM 上下文，也不计入上下文估算。</summary>
public class BashContextEstimateTests
{
    [Fact]
    public void ExcludedBashOutputIsNotEstimated()
    {
        var output = new string('x', 200_000);
        var withExcluded = new ChatMessage[]
        {
            new BashExecutionMessage("!!", output, 0, false, false, 0) { ExcludeFromContext = true },
        };
        var without = new ChatMessage[]
        {
            new BashExecutionMessage("!", output, 0, false, false, 0),
        };

        var excluded = Compaction.EstimateContextTokens(withExcluded);
        var counted = Compaction.EstimateContextTokens(without);

        Assert.Equal(0, excluded.Tokens);
        Assert.True(counted.Tokens > 0);
    }
}
