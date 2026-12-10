using System.Text.Json;
using System.Text.Json.Serialization;
using Pi.Ai.Models;
using Pi.Ai.Providers;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.7.0 / 1.8.0：imageOutput 统计与计价、图片/分类选项的 aspectRatio/size/sessionId。</summary>
public class ImageUsageTests
{
    [Fact]
    public void ImageOutputTokensArePricedWithTheirOwnRate()
    {
        var model = new ModelSpec
        {
            Id = "img", Name = "Img", Api = "openrouter-images", Provider = "openrouter", BaseUrl = "",
            Cost = new ModelCostRates(1, 2) { ImageOutput = 10 },
        };
        var usage = new Usage(100, 100) { ImageOutput = 50 };

        var priced = ModelOperations.CalculateCost(model, usage);

        // 50 图片 token 按 10/M 计 0.0005，其余 50 输出 token 按 2/M 计 0.0001；输入 100 按 1/M 计 0.0001。
        Assert.Equal(0.0006, priced.Cost!.Output, 6);
        Assert.Equal(0.0007, priced.Cost.Total, 6);
    }

    [Fact]
    public void OptionsCarryImageAndSessionFields()
    {
        var images = new ImagesOptions
        {
            AspectRatio = "1:1", Size = "1024x1024", SessionId = "sess",
        };
        var classifier = new ClassifierOptions { SessionId = "sess" };

        Assert.Equal("1:1", images.AspectRatio);
        Assert.Equal("1024x1024", images.Size);
        Assert.Equal("sess", images.SessionId);
        Assert.Equal("sess", classifier.SessionId);
        Assert.Equal(1000, new Usage(1, 1) { ImageOutput = 1000 }.ImageOutput);
    }

    [Fact]
    public void BedrockCatalogDeclaresReasoningReplayFalse()
    {
        var model = All.GetBuiltinModel("amazon-bedrock", "us.anthropic.claude-opus-5-5");
        Assert.NotNull(model);
        Assert.False(model.Compat?.Bool("supportsReasoningReplay"));
    }
}
