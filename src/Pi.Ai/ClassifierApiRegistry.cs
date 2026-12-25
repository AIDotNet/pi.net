using Pi.Ai.Models;
using Pi.Ai.Types;

namespace Pi.Ai;

/// <summary>结构化分类器 API 提供者。对应 TS <c>ClassifierApiProvider</c>。</summary>
public interface IClassifierApiProvider
{
    /// <summary>API 名（如 "openai-decisions"、"pi-decision"）。</summary>
    string Api { get; }

    Task<ClassifierResult> ClassifyAsync(ModelSpec model, ClassifierContext context,
        ClassifierOptions? options, CancellationToken cancellationToken);
}

/// <summary>
/// 分类器 API 注册表：按 <c>model.api</c> 分发结构化分类。对应 TS
/// <c>classifier-api-registry.ts</c>——注册时包一层 api 匹配校验。
/// </summary>
public static class ClassifierApiRegistry
{
    private sealed record Registered(IClassifierApiProvider Provider, string? SourceId);

    private static readonly Dictionary<string, Registered> Registry = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    private sealed class WrappedProvider(IClassifierApiProvider provider) : IClassifierApiProvider
    {
        public string Api => provider.Api;

        public Task<ClassifierResult> ClassifyAsync(ModelSpec model, ClassifierContext context,
            ClassifierOptions? options, CancellationToken cancellationToken)
        {
            if (model.Api != provider.Api)
            {
                throw new InvalidOperationException($"Mismatched api: {model.Api} expected {provider.Api}");
            }

            return provider.ClassifyAsync(model, context, options, cancellationToken);
        }
    }

    /// <summary>注册（或替换）一个 API 的分类器实现。</summary>
    public static void Register(IClassifierApiProvider provider, string? sourceId = null)
    {
        lock (Gate)
        {
            Registry[provider.Api] = new Registered(new WrappedProvider(provider), sourceId);
        }
    }

    /// <summary>按 API 名取实现；未注册返回 null。</summary>
    public static IClassifierApiProvider? Get(string api)
    {
        lock (Gate)
        {
            return Registry.TryGetValue(api, out var registered) ? registered.Provider : null;
        }
    }
}
