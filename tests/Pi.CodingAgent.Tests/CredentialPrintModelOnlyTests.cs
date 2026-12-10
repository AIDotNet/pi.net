// ============================================================================
// Upstream 1.8.0 #12667: `pi auth print-api-key --model <model>` with no
// --provider must also consider providers configured only through an env var
// (they have no stored credential entry). Mirrors upstream's vi.stubEnv test.
// ============================================================================

using Pi.Ai.Auth;
using Pi.CodingAgent.Cli;
using Pi.CodingAgent.Core;
using Xunit;

namespace Pi.CodingAgent.Tests;

public sealed class CredentialPrintModelOnlyTests
{
    private sealed class EmptyCredentialStore : ICredentialStore
    {
        public Task<Credential?> ReadAsync(string providerId, CancellationToken cancellationToken = default)
            => Task.FromResult<Credential?>(null);

        public Task<IReadOnlyList<CredentialInfo>> ListAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<CredentialInfo>>([]);

        public Task<Credential?> ModifyAsync(
            string providerId,
            Func<Credential?, Task<Credential?>> fn,
            CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task DeleteAsync(string providerId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task ResolvesModelWithoutProviderForKeyFromEnvironment()
    {
        const string name = "OPENAI_API_KEY";
        var previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "env-test-key");
        try
        {
            var runtime = await ModelRuntime.CreateAsync(new CreateModelRuntimeOptions
            {
                Credentials = new EmptyCredentialStore(),
                ModelsPathDisabled = true,
                ModelsStore = new InMemoryCodingAgentModelsStore(),
                AllowModelNetwork = false,
            });

            var value = await CredentialPrint.ResolveCredentialForPrintAsync(
                CliArgs.Parse(["--model", "openai/gpt-5.5"]), runtime, AuthCommandKind.ApiKey);

            Assert.Equal("env-test-key", value);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }
}
