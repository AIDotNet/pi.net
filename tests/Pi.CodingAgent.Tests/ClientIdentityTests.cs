using Pi.Ai.Utils;
using Pi.CodingAgent.Core;
using Xunit;

namespace Pi.CodingAgent.Tests;

/// <summary>
/// <c>core/client-identity.ts</c> 测试：pi 如何向 provider 标识自己，取代已被上游并入 pi-ai 的
/// <c>core/provider-attribution.ts</c>。
/// </summary>
public sealed class ClientIdentityTests : IDisposable
{
    private readonly string? _previousTelemetry = Environment.GetEnvironmentVariable("PI_TELEMETRY");

    public ClientIdentityTests() => Environment.SetEnvironmentVariable("PI_TELEMETRY", null);

    public void Dispose() => Environment.SetEnvironmentVariable("PI_TELEMETRY", _previousTelemetry);

    private static SettingsManager Settings(bool installTelemetry)
        => SettingsManager.InMemory(new Settings { EnableInstallTelemetry = installTelemetry });

    [Fact]
    public void UsesADetailedUserAgentWithTheAgentVersion()
    {
        var identity = ClientIdentitySource.GetClientIdentity(Settings(installTelemetry: false));

        Assert.Same(UserAgentMode.Detailed, identity.UserAgent);
        Assert.Equal(Config.Version, identity.Version);
        Assert.StartsWith($"pi/{Config.Version} (", Identity.FormatUserAgent(identity));
    }

    /// <summary>上游 1.7.0：安装遥测移除后，无论旧设置或 PI_TELEMETRY 为何都不再附带归属头。</summary>
    [Fact]
    public void NoAttributionAfterInstallTelemetryRemoval()
    {
        foreach (var setting in new[] { true, false })
        {
            var identity = ClientIdentitySource.GetClientIdentity(Settings(setting));
            Assert.True(identity.AttributionSet);
            Assert.Null(identity.Attribution);
            Assert.Empty(Identity.GetAttributionHeaders(
                new ClientIdentityTarget("openrouter", "https://openrouter.ai/api/v1"), identity));
        }
        Environment.SetEnvironmentVariable("PI_TELEMETRY", "1");
        Assert.Null(ClientIdentitySource.GetClientIdentity(Settings(true)).Attribution);
    }
}
