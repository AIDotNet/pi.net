using Pi.Ai.Api;
using Pi.Ai.Auth;
using Pi.Ai.Auth.OAuth;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Ai.Utils;

namespace Pi.Ai.Providers;

/// <summary>
/// Radius 网关 provider：随包基线目录 + 动态刷新目录（凭据扩展字段 / 网络）。
/// 对应 TS <c>providers/radius.ts</c> 的 <c>radiusProvider</c>。
/// <para>取到动态目录后它**替换**基线目录（不是叠加）：组织停用的模型不该从随包目录里重新冒出来。</para>
/// <para>刷新经 ModelsStore 管道做事务化持久化（TS <c>context.publish</c>）：启动时从存储快照恢复、
/// legacy 凭据缓存导入落库、网络刷新写回，见 <see cref="RefreshModels"/>。</para>
/// </summary>
public sealed class RadiusProvider : IProvider, IImagesProvider, IClassifierProvider
{
    private readonly IReadOnlyList<ModelSpec> _baseline;
    private readonly string _origin;

    /// <summary>
    /// 本账号的网关目录；<c>null</c> 表示**尚未取得**任何目录（此时回落到基线目录）。
    /// 对应 TS <c>let dynamicModels: Model[] | undefined</c>。
    /// </summary>
    private IReadOnlyList<ModelSpec>? _dynamic;

    /// <summary>网关在认证后的 <c>/v1/config</c> 中为当前账号推荐的默认 chat 模型 id。</summary>
    private string? _defaultModelId;

    public RadiusProvider(string id = "radius", string name = "Radius", string? gateway = null,
        HttpClient? httpClient = null)
    {
        Id = id;
        Name = name;
        Gateway = RadiusConfig.NormalizeGatewayUrl(gateway ?? RadiusConfig.DefaultRadiusGateway);
        _origin = RadiusConfig.GatewayOrigin(Gateway);
        HttpClient = httpClient;
        _baseline = Gateway == RadiusConfig.NormalizeGatewayUrl(RadiusConfig.DefaultRadiusGateway)
            ? BuiltinCatalog.All("radius").Select(model => model with { Provider = id }).ToList()
            : [];
    }

    public string Id { get; }

    public string Name { get; }

    public string? BaseUrl => null;

    /// <summary>规范化后的网关地址。</summary>
    public string Gateway { get; }

    internal HttpClient? HttpClient { get; }

    public ProviderAuth Auth => new()
    {
        ApiKey = new EnvApiKeyAuth("Radius API key", ["RADIUS_API_KEY"]),
        OAuth = new LazyOAuthAuth(Name, () => OAuthFlows.LoadRadius(
            new RadiusOAuth.Options(Name, Gateway), HttpClient)),
    };

    /// <summary>当前生效的 chat 模型目录。对应 TS <c>getModels</c> 的 chat 过滤。</summary>
    public IReadOnlyList<ModelSpec> GetModels()
        => ResolveModels(_baseline, _dynamic).Where(model => model.Type == ModelType.Chat).ToList();

    /// <summary>当前生效的全类别目录。对应 TS <c>getAllModels</c>。</summary>
    public IReadOnlyList<ModelSpec> GetAllModels() => ResolveModels(_baseline, _dynamic);

    /// <summary>当前账户由网关推荐的默认 chat 模型 id（仅经网络认证刷新后有效）。</summary>
    public string? GetDefaultModelId() => _defaultModelId;

    public bool HasDynamicDefaultModel => true;

    public IReadOnlyList<string> ChatApis => ["pi-messages"];

    public IReadOnlyList<string> ClassifierApis => ["pi-decision"];

    public IReadOnlyList<string> ImageApis => ["pi-image"];

    /// <summary>
    /// 对应 TS <c>getModels: () => dynamicModels ?? baselineModels</c>：网关目录**替换**随包基线目录，
    /// 而不是叠加在它之上。Radius 组织管理员可以停用模型，一旦取到目录，被停用的模型就不该从随包
    /// 目录里重新冒出来；基线目录只覆盖「还没有任何目录」的那段时间。
    /// </summary>
    /// <remarks>
    /// 上游 <c>43d376399</c>（R2 漂移）把这里从「叠加」改成「替换」。
    /// </remarks>
    public static IReadOnlyList<ModelSpec> ResolveModels(
        IReadOnlyList<ModelSpec> baseline,
        IReadOnlyList<ModelSpec>? dynamic)
        => dynamic ?? baseline;

    /// <summary>
    /// 刷新钩子，接入 ModelsStore 支撑的刷新链。对应 TS <c>refreshModels(context)</c>。
    /// </summary>
    public Func<RefreshModelsContext, Task>? RefreshModels => RefreshModelsAsync;

    /// <summary>
    /// 刷新动态目录（对应 TS <c>radius.ts</c>）：
    /// ① 只恢复 <c>Source == origin</c> 的存储快照（防止跨网关复用缓存目录与 baseUrl），并清空内存默认推荐；
    /// ② 网络刷新前校验 OAuth 凭据由当前网关签发，防止把一个网关的 token 发往另一个网关；
    /// ③ 拉取 <c>/v1/config</c> 后无条件覆盖目录、写入 <c>Source = origin</c>，并更新 <c>defaultModel</c>。
    /// </summary>
    private async Task RefreshModelsAsync(RefreshModelsContext context)
    {
        var oauth = context.Credential as Credential.OAuth;
        var stored = string.Equals(context.Stored?.Source, _origin, StringComparison.Ordinal)
            ? context.Stored
            : null;
        var restored = stored?.Models
            .Where(model => model.Provider == Id
                && model.Type is ModelType.Chat or ModelType.Classifier or ModelType.Image)
            .ToList();

        // 磁盘缓存可能属于先前账号；只有本次认证网络刷新成功才更新推荐默认模型。
        var published = await context.Publish(new ModelsPublication
        {
            Update = () =>
            {
                if (restored is not null) _dynamic = restored;
                _defaultModelId = null;
            },
        }).ConfigureAwait(false);
        if (!published || !context.AllowNetwork || context.Signal.IsCancellationRequested) return;

        if (oauth is not null)
        {
            try
            {
                RadiusConfig.AssertCredentialGateway(oauth, Gateway);
            }
            catch (Exception error)
            {
                throw new ModelsError(ModelsErrorCode.OAuth, $"Model refresh failed for {Id}", error);
            }
        }

        var apiKey = oauth is not null ? oauth.Access : (context.Credential as Credential.ApiKey)?.Key;
        if (string.IsNullOrEmpty(apiKey)) return;

        var config = await RadiusProviderConfig.LoadGatewayConfigAsync(Gateway, apiKey, HttpClient, context.Signal)
            .ConfigureAwait(false);
        if (context.Signal.IsCancellationRequested) return;
        var refreshed = RadiusProviderConfig.AllFromConfig(Id, config);
        await context.Publish(new ModelsPublication
        {
            Persist = new ModelsStoreEntry { Models = refreshed, CheckedAt = NowMs(), Source = _origin },
            Update = () =>
            {
                _dynamic = refreshed;
                _defaultModelId = config.DefaultModel;
            },
        }).ConfigureAwait(false);
    }

    /// <summary>TS 的 <c>Date.now()</c>（Unix 毫秒）。</summary>
    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public IAssistantMessageEventStream Stream(ModelSpec model, IReadOnlyList<ChatMessage> context,
        IReadOnlyDictionary<string, object?>? options = null)
        => StreamSimple(model, context, options);

    public IAssistantMessageEventStream StreamSimple(ModelSpec model, IReadOnlyList<ChatMessage> context,
        IReadOnlyDictionary<string, object?>? options = null)
        => LazyApis.PiMessagesApi().StreamSimple(model, new TranscriptContext(context), options);

    /// <summary>上游 1.7.0：<c>pi-image</c> 图片生成（网关 /image 端点）。</summary>
    public Task<AssistantImages> GenerateImagesAsync(ModelSpec model, ImagesContext context,
        ImagesOptions? options, CancellationToken cancellationToken)
        => PiImage.GenerateImages(model, context, options, HttpClient, cancellationToken);

    /// <summary>上游 1.6.1：<c>pi-decision</c> 结构化分类（网关 /decision 端点）。</summary>
    public Task<ClassifierResult> ClassifyAsync(ModelSpec model, ClassifierContext context,
        ClassifierOptions? options, CancellationToken cancellationToken)
        => PiDecision.ClassifyAsync(model, context, options, HttpClient, cancellationToken);
}

/// <summary>radiusProvider 的选项。对应 TS <c>RadiusProviderOptions</c>（providers/radius.ts）。</summary>
public sealed record RadiusProviderOptions
{
    public string? Id { get; init; }

    public string? Name { get; init; }

    public string? Gateway { get; init; }
}

/// <summary>
/// Radius provider 工厂。对应 TS <c>providers/radius.ts</c> 的 <c>radiusProvider(options)</c>。
/// </summary>
public static class Radius
{
    public static IProvider Provider(RadiusProviderOptions? options = null) => new RadiusProvider(
        options?.Id ?? "radius",
        options?.Name ?? "Radius",
        options?.Gateway);
}
