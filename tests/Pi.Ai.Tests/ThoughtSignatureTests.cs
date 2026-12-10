using Pi.Ai.Api;
using Xunit;

namespace Pi.Ai.Tests;

/// <summary>上游 1.8.0：Gemini 兼容主机返回 URL-safe base64 思考签名，重放时不得丢弃。</summary>
public class ThoughtSignatureTests
{
    [Fact]
    public void UrlSafeBase64SignatureIsAccepted()
    {
        var signature = "ABC-def_012345==";
        Assert.Equal(signature, GoogleShared.ResolveThoughtSignature(true, signature));
    }

    [Fact]
    public void StandardBase64SignatureStillAccepted()
    {
        var signature = "ABC+/def012345==";
        Assert.Equal(signature, GoogleShared.ResolveThoughtSignature(true, signature));
    }

    [Fact]
    public void NonBase64SignatureIsRejected()
    {
        Assert.Null(GoogleShared.ResolveThoughtSignature(true, "not base64!"));
        Assert.Null(GoogleShared.ResolveThoughtSignature(false, "ABCdef01"));
    }
}
