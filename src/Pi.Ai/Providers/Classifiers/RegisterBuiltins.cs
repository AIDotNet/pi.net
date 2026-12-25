using Pi.Ai.Api;
using Pi.Ai.Models;
using Pi.Ai.Types;

namespace Pi.Ai.Providers.Classifiers;

/// <summary>
/// 内置分类器 API 提供者注册。对应 TS <c>providers/classifiers/register-builtins.ts</c>：
/// 供 <c>models.json</c> 自定义 provider 按 <c>model.api</c> 直接分发到内建分类 API。
/// </summary>
public static class RegisterBuiltins
{
    private sealed class DelegateClassifierApiProvider(
        string api,
        Func<ModelSpec, ClassifierContext, ClassifierOptions?, CancellationToken, Task<ClassifierResult>> classify)
        : IClassifierApiProvider
    {
        public string Api => api;

        public Task<ClassifierResult> ClassifyAsync(ModelSpec model, ClassifierContext context,
            ClassifierOptions? options, CancellationToken cancellationToken)
            => classify(model, context, options, cancellationToken);
    }

    /// <summary>注册全部内置分类器 API（幂等，已注册的不覆盖自定义替换）。</summary>
    public static void RegisterAll()
    {
        RegisterIfMissing(CloudflareWorkersAiSystemOne.ApiName, (model, context, options, ct) =>
            CloudflareWorkersAiSystemOne.ClassifyAsync(model, context, options, cancellationToken: ct));
        RegisterIfMissing("llama-cpp-classify", (model, context, options, ct) =>
            LlamaCppClassify.Classify(model, context, options, cancellationToken: ct));
        RegisterIfMissing(OpenAiDecisions.ApiName, (model, context, options, ct) =>
            OpenAiDecisions.ClassifyAsync(model, context, options, cancellationToken: ct));
        RegisterIfMissing(PiDecision.ApiName, (model, context, options, ct) =>
            PiDecision.ClassifyAsync(model, context, options, cancellationToken: ct));
        RegisterIfMissing(TypesafeSystemOne.ApiName, (model, context, options, ct) =>
            TypesafeSystemOne.ClassifyAsync(model, context, options, cancellationToken: ct));
    }

    private static void RegisterIfMissing(
        string api,
        Func<ModelSpec, ClassifierContext, ClassifierOptions?, CancellationToken, Task<ClassifierResult>> classify)
    {
        if (ClassifierApiRegistry.Get(api) is null)
        {
            ClassifierApiRegistry.Register(new DelegateClassifierApiProvider(api, classify));
        }
    }
}
