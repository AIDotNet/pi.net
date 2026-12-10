using Pi.Ai.Api;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.6.1：OpenRouter 的 native_finish_reason 并入 rawStopReason，供重试与诊断使用。</summary>
public class OpenRouterFinishReasonTests
{
    [Fact]
    public void NativeReasonIsAppended()
    {
        Assert.Equal("stop.MALFORMED_RESPONSE",
            OpenAiCompletions.FormatRawStopReason("stop", "MALFORMED_RESPONSE"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MissingNativeReasonKeepsPlainFinishReason(string? native)
    {
        Assert.Equal("stop", OpenAiCompletions.FormatRawStopReason("stop", native));
    }
}
