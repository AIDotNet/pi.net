using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Chord.Context;
using Pi.Chord.Services;
using Pi.Durable.Env;
using Pi.Durable.Session;
using Pi.Durable.Types;

namespace Pi.Durable.Harness;

using System.Text.Json.Serialization;

using JsonDict = System.Collections.Generic.IReadOnlyDictionary<string, object?>;

/// <summary>经 pi-ai <see cref="Models"/> 解析的 provider 与模型 ID。对应 TS <c>ModelRef</c>。</summary>
public sealed record ModelRef(string Provider, string ModelId);

/// <summary>
/// 用户输入：用户消息的内容块列表。对应 TS <c>UserInput = UserMessage["content"]</c>。
/// </summary>
public static class UserInput
{
    /// <summary>空输入（TS 的空 content 数组）。</summary>
    public static IReadOnlyList<ContentBlock> Empty { get; } = [];
}

/// <summary>
/// 宿主提交草稿：可能启动一次运行的用户输入，或被动条目写入。
/// 对应 TS <c>SubmissionDraft</c>（判别联合，C# 以抽象 record 承载）。
/// </summary>
public abstract record SubmissionDraft
{
    /// <summary>wire 判别符："input" / "write"。</summary>
    public abstract string Type { get; }

    /// <summary>宿主提供的去重键（对话作用域）。</summary>
    public string? RequestId { get; init; }

    /// <summary>用户输入提交。</summary>
    public sealed record Input : SubmissionDraft
    {
        public override string Type => "input";

        public required IReadOnlyList<ContentBlock> Content { get; init; }

        /// <summary>忙碌时的处置："steer" / "followUp" / "reject"。</summary>
        public string? WhenBusy { get; init; }

        /// <summary>
        /// 空闲时的处置："reject" 表示对话没有运行时以 <see cref="ConversationIdle"/> 拒绝且不写任何内容，
        /// 因此这条输入永远不会启动一次运行。配 <c>WhenBusy: "steer"</c> 时改为接管当前运行，接管不了就拒绝。
        /// </summary>
        public string? WhenIdle { get; init; }

        /// <summary>
        /// 排队期间 <c>Conversation.abort()</c> 与中止级联如何处置：<c>withdraw</c>（默认）结算为
        /// <c>unanswered(aborted)</c>；<c>keep</c> 留在队列里，等下一次输入放置并回答它。
        /// 适用于发送方无法撤回的输入，例如另一个 agent 的消息。对应 TS <c>onAbort</c>。
        /// </summary>
        public string? OnAbort { get; init; }
    }

    /// <summary>
    /// continue 提交：不为对话追加用户消息，直接在现有上下文上起一次运行。只在空闲时受理——忙碌对话以
    /// <see cref="ConversationBusy"/> 拒绝，它从不排队；<c>pi.inbox</c> 里留着的排队项先被放置并一起并入这次运行。
    /// 上下文没有可回答的东西（空的，或以上一次回答结尾）时，运行不发送请求就以 <c>nothing_to_answer</c> 结算为
    /// unanswered。对应 TS <c>{ type: "continue" }</c>。
    /// </summary>
    public sealed record Continue : SubmissionDraft
    {
        public override string Type => "continue";
    }

    /// <summary>被动条目写入提交。</summary>
    public sealed record Write : SubmissionDraft
    {
        public override string Type => "write";

        public required EntryDraft Entry { get; init; }
    }
}

/// <summary>已结算（done / unanswered）的提交记录。对应 TS <c>SettledSubmissionRecord</c>。</summary>
public sealed record SettledSubmissionRecord(SubmissionRecord Record)
{
    /// <summary>底层记录；<see cref="SubmissionRecord"/> 携带终态 <see cref="SubmissionStatus"/>。</summary>
    public SubmissionRecord Record { get; } = Record;
}

/// <summary>终态任务的回执视图。对应 TS <c>SettledTask&lt;R&gt;</c>（C# 无泛型结果参数：R 擦除）。</summary>
public sealed record SettledTask(TaskRecord Record)
{
    /// <summary>底层记录的状态必须已是终态。</summary>
    public TaskState State => Record.State;
}

/// <summary>一个对话 <c>pi.usage</c> 的解析视图。对应 TS <c>UsageState</c>。</summary>
public sealed record UsageState
{
    public required IReadOnlyDictionary<string, Pi.Ai.Types.Usage> Models { get; init; }

    public required IReadOnlyDictionary<string, Pi.Ai.Types.Usage> Tools { get; init; }
}

/// <summary>一次已被受理的持久化提交的宿主句柄。对应 TS <c>Submission</c>。</summary>
public interface ISubmission
{
    SubmissionId Id { get; }

    Task<SubmissionRecord> StatusAsync(Context context);

    Task<SettledSubmissionRecord> WaitAsync(Context context);

    /// <summary>返回 "aborted" / "already_placed" / "settled"。</summary>
    Task<string> AbortAsync(Context context);
}

/// <summary><c>Conversation.abort()</c> 的选项。对应 TS <c>ConversationAbortOptions</c>。</summary>
public sealed record ConversationAbortOptions
{
    /// <summary>
    /// 跨后台边界：受理时标记可达的每个存活任务（无视后台标记）、撤回可达对话的排队输入，
    /// 并等待这些任务终态、对话普通空闲。之后创建的后台工作既不标记也不等待。
    /// </summary>
    public bool Background { get; init; }
}

/// <summary>
/// 绑定到一次调用的对话操作，供任务与工具使用。调用结束后拒绝；被动条目改为普通事务写入。
/// 对应 TS <c>ConversationHandle</c>。
/// </summary>
public interface IConversationHandle
{
    ConversationId Id { get; }

    Task<ISubmission> SubmitAsync(SubmissionDraft submission, Context context);

    /// <summary>
    /// 在调用方（任务的 <c>runtime.CommitAsync</c>、工具的 <c>api.CommitAsync</c>）的提交内受理一次提交，规则同
    /// <see cref="IConversation.SubmitAsync(ITx, SubmissionDraft)"/>；条目带上该任务的 <c>byTaskId</c>。
    /// 调用已中止时拒绝。对应 TS <c>ConversationHandle.submit(tx, draft)</c>。
    /// </summary>
    Task<SubmissionId> SubmitAsync(ITx tx, SubmissionDraft submission);

    /// <summary><c>Conversation.abort()</c>：撤回排队输入、中止普通属主范围并等待其空闲。</summary>
    Task AbortAsync(Context context, ConversationAbortOptions? options = null);

    /// <summary>对话的普通属主范围没有存活非后台任务时完成。</summary>
    Task WaitForIdleAsync(Context context);
}

/// <summary>工具结果请求的 post-tools 控制。对应 TS <c>ToolControl</c>。</summary>
public sealed record ToolControl
{
    public IReadOnlyList<string>? AddTools { get; init; }

    public bool Terminate { get; init; }

    public string? Handoff { get; init; }
}

/// <summary>关于一次调用的模型与 UI 可见备注（如截断或 spill 路径）。对应 TS <c>ToolDiagnostic</c>。</summary>
public sealed record ToolDiagnostic
{
    /// <summary>"info" / "warn" / "error"。</summary>
    public required string Severity { get; init; }

    public required string Message { get; init; }

    public string? Code { get; init; }
}

/// <summary>一次工具执行的结果。对应 TS <c>ToolExecutionResult&lt;TDetails&gt;</c>（C# 侧 details 擦除为 object?）。</summary>
/// <summary>
/// 工具返回「停放」而不是结果：睡到 <see cref="Until"/> / 等 <see cref="Signals"/>；调用不持运行，
/// 到点或信号到达后以同一参数再次执行。对应 TS <c>ToolPark</c> 的 sleep 分支。
/// </summary>
public sealed record ToolPark
{
    /// <summary>停放时保存的调用内检查点，恢复时经 <see cref="IToolExecutionApi.Checkpoint"/> 读回。</summary>
    public object? Checkpoint { get; init; }

    /// <summary>醒来的时钟（Unix 毫秒）；只等信号时可空。</summary>
    public long? Until { get; init; }

    /// <summary>等待的信号键。</summary>
    public IReadOnlyList<SignalKey>? Signals { get; init; }

    /// <summary>等待这些任务落定（wait park）；与 Until/Signals 互斥。对应 TS <c>ToolPark.wait.on</c>。</summary>
    public IReadOnlyList<TaskId<object?>>? On { get; init; }

    /// <summary>等待子任务时的连接策略；缺省 fail-fast。对应 TS <c>policy</c>。</summary>
    public JoinPolicy? Policy { get; init; }
}

public sealed record ToolExecutionResult
{
    /// <summary>缺省：保留的 <c>output()</c> 文本成为内容。</summary>
    public IReadOnlyList<ContentBlock>? Content { get; init; }

    public bool IsError { get; init; }

    /// <summary>缺省：最后一次 <c>details()</c> 的值成为 details。</summary>
    public object? Details { get; init; }

    /// <summary>追加在 <c>api.diagnostic()</c> 记录之后。</summary>
    public IReadOnlyList<ToolDiagnostic>? Diagnostics { get; init; }

    /// <summary>执行自身的花费（如模型调用）；存于结果与 <c>pi.usage.tools</c>。</summary>
    public Pi.Ai.Types.Usage? Usage { get; init; }

    public ToolControl? Control { get; init; }

    /// <summary>非 null：这次执行停放而不是给出结果。对应 TS <c>ToolPark</c>。</summary>
    public ToolPark? Park { get; init; }
}

/// <summary>一轮的工具是并行还是按调用顺序逐个执行。对应 TS <c>ToolExecutionMode</c>。</summary>
[JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<ToolExecutionMode>))]
public enum ToolExecutionMode
{
    Parallel,
    Sequential,
}

/// <summary>边界放置一种模式的多少个排队项。对应 TS <c>QueueMode</c>。</summary>
[JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<QueueMode>))]
public enum QueueMode
{
    All,
    OneAtATime,
}

/// <summary>
/// 一次工具调用可用的操作。普通对象，包装器可展开。调用结束后每个操作都拒绝。
/// 对应 TS <c>ToolExecutionApi&lt;TDetails&gt;</c>（C# 侧 details 擦除为 object?）。
/// </summary>
/// <summary>一次嵌套工具调用的选项。对应 TS <c>executeTool()</c> 的 options。</summary>
public sealed record ExecuteToolOptions
{
    /// <summary>调用键；缺省按调用内递增序号取（脚本里的 <c>c1</c>/<c>c2</c> 由调用方给）。</summary>
    public string? Key { get; init; }

    /// <summary><c>false</c>：不向槽位提交运行输出/明细/诊断（结果仍带）。</summary>
    public bool? Progress { get; init; }

    /// <summary>宿主重启时丢弃这次嵌套调用（不复用它的结果）。</summary>
    public bool AbandonOnRestart { get; init; }

    /// <summary>
    /// 上游 d3a56cf94：调用命名的是该命名空间下尚未列出的工具（<c>&lt;namespace&gt;__&lt;tool&gt;</c>）。
    /// 在命名空间的工具里按名解析（忽略大小写/标点），以解析后的工具名执行和记 hook。
    /// </summary>
    public string? Namespace { get; init; }
}

public interface IToolExecutionApi : IDocumentObserver, IDocumentReader
{
    TaskId<object?> TaskId { get; }

    ConversationId ConversationId { get; }

    string CallId { get; }

    /// <summary>从停放恢复时的唤醒原因（signal/time/expired）；首次执行为 null。对应 TS <c>api.wake</c>。</summary>
    string? Wake { get; }

    /// <summary>上一次停放保存的检查点；首次执行或检查点无内容时为 null。对应 TS <c>api.checkpoint</c>。</summary>
    object? Checkpoint { get; }

    /// <summary>工具任务所处阶段的注册表快照。</summary>
    IRegistrySnapshot Registry { get; }

    /// <summary>调用方对话的 agent，按工具任务的阶段解析。</summary>
    Task<Agent> AgentAsync(Context context);

    /// <summary>
    /// 模型目录里的模型形状（图片输入限制等）。对应 TS <c>api.models.getModel(provider, modelId)</c>；
    /// 未找到时为 null。
    /// </summary>
    ModelSpec? GetModel(string provider, string modelId);

    /// <summary>由 <see cref="HarnessOptions.EnvFactory"/> 为本次调用构建；无环境为 undefined。</summary>
    IExecutionEnv? Env { get; }

    /// <summary>
    /// 把另一个工具作为**嵌套 durable 调用**跑一次。没有 key 时按调用内递增序号取键；
    /// 同一 key 重放时不会重复执行工具，直接拿已存结果。对应 TS <c>api.executeTool()</c>。
    /// </summary>
    Task<ToolExecutionResult> ExecuteToolAsync(
        string name, object? arguments, Context context, ExecuteToolOptions? options = null);

    /// <summary>
    /// Harness 时钟（<see cref="HarnessOptions.Now"/>），用于脚本超时等在重启后仍可比较的时刻。
    /// 对应 TS <c>ToolExecutionApi.now()</c>。
    /// </summary>
    long Now();

    /// <summary>调用方：<c>model</c> 或 <c>tools</c>（嵌套调用）。对应 TS <c>ToolExecutionApi.caller</c>。</summary>
    string Caller { get; }

    /// <summary>
    /// 追加运行输出；结果缺省 content 时成为内容。<paramref name="skipped"/> 计此块之前被省略的输出。
    /// </summary>
    void Output(string chunk, ShellOutputSkip? skipped = null);

    /// <summary>同 <see cref="Output(string, ShellOutputSkip?)"/> 的字节重载。</summary>
    void Output(byte[] chunk, ShellOutputSkip? skipped = null);

    /// <summary>
    /// 本次调用输出保留的尾部与进度提交节奏，用于 <c>ShellExecOptions.window</c>；
    /// 工具保留输出头部时为 undefined（不能接受 skip）。
    /// </summary>
    ShellOutputWindow? OutputWindow { get; }

    /// <summary>记录关于本次调用的模型可见备注。</summary>
    void Diagnostic(ToolDiagnostic diagnostic);

    /// <summary>替换运行中的 details；结果缺省 details 时最后一次值生效。</summary>
    Task DetailsAsync(object? value, Context context);

    Task<T> CommitAsync<T>(Func<ITx, Task<T>> change, Context context);

    /// <summary>读取命名的首写必胜 memo；不存在为 undefined。</summary>
    Task<object?> MemoAsync(string name, Context context);

    /// <summary>写入 memo（首写必胜），并解析为生效值。</summary>
    Task<object> MemoAsync(string name, object candidate, Context context);

    Task<TaskId<object?>> CreateTaskAsync(
        AnyDurableTask task, object? input, TaskOptions options, Context context);

    Task<TaskRecord?> GetTaskAsync(TaskId<object?> id, Context context);

    Task<SettledTask> WaitForTaskAsync(TaskId<object?> id, Context context);

    /// <summary>既有对话的调用内句柄，例如本工具在 <c>commit()</c> 中创建的对话。</summary>
    Task<IConversationHandle?> ConversationAsync(ConversationId id, Context context);
}

/// <summary>
/// 注册表中的可执行工具。只有 pi-ai 工具字段进入转录。对应 TS
/// <c>ToolRegistration&lt;TParameters, TDetails&gt;</c>（C# 无 TSchema 泛型：参数经
/// <see cref="ToolSchema"/> 承载，args 以 JSON 字典表达）。
/// </summary>
public interface IToolRegistration
{
    string Name { get; }

    string Description { get; }

    ToolSchema Parameters { get; }

    /// <summary>中断的执行在恢复时可否重跑。缺省 "unsafe"。</summary>
    string? Replay { get; }

    /// <summary>缺省跟随设置 <c>toolExecution</c>；一次 sequential 调用使整轮 sequential。</summary>
    ToolExecutionMode? ExecutionMode { get; }

    ToolOutputLimits? OutputLimits { get; }

    /// <summary>
    /// 校验前修复模型常见的参数错误（如数组位置放了 JSON 字符串）。必须纯且不得改参：
    /// 重试重跑；结果仍按 <see cref="Parameters"/> 校验。
    /// </summary>
    object? PrepareArguments(object args);

    Task<ToolExecutionResult> ExecuteAsync(object args, IToolExecutionApi api, Context context);
}

/// <summary>工具输出保留限制。对应 TS <c>outputLimits</c> 形状。</summary>
public sealed record ToolOutputLimits
{
    public int? MaxBytes { get; init; }

    public int? MaxLines { get; init; }

    /// <summary>"head" / "tail"。</summary>
    public string? Retain { get; init; }
}

/// <summary>
/// 一次调用所绑定的对话句柄可用的中止信号与结束检查。对应 TS <c>InvocationBinding</c>
///（<c>{ signal, check() }</c>）：<c>Check</c> 在调用结束后抛出。
/// </summary>
public sealed record InvocationBinding
{
    public required CancellationToken Signal { get; init; }

    public required Action Check { get; init; }
}

/// <summary>
/// 调度器不经任务代码写入的终局结果（faulted / orphaned）。对应 TS <c>SchedulerOutcome</c>。
/// </summary>
public sealed record SchedulerOutcome
{
    /// <summary>仅 <see cref="TaskOutcomeStatus.Faulted"/> 或 <see cref="TaskOutcomeStatus.Orphaned"/>。</summary>
    public required TaskOutcomeStatus Status { get; init; }

    public TaskOutcomeError? Error { get; init; }

    public string? Reason { get; init; }

    /// <summary>转换为持久化终局记录。</summary>
    public TaskOutcome ToOutcome() => new() { Status = Status, Error = Error, Reason = Reason };

    public static SchedulerOutcome Orphaned(string reason)
        => new() { Status = TaskOutcomeStatus.Orphaned, Reason = reason };

    public static SchedulerOutcome Faulted(string message, object? detail = null)
        => new()
        {
            Status = TaskOutcomeStatus.Faulted,
            Error = new TaskOutcomeError { Message = message, Detail = detail },
        };

    public static SchedulerOutcome From(TaskOutcome outcome)
        => new() { Status = outcome.Status, Error = outcome.Error, Reason = outcome.Reason };
}

/// <summary>
/// 擦除的任务迁移委托：把活动输入与 checkpoint 迁移到更新版本。对应 TS <c>migrate</c>。
/// 擦除定义的 <see cref="AnyDurableTask.Migrate"/> 必须以此形状承载。
/// </summary>
public delegate (object? Input, object? Checkpoint) ErasedMigrate(
    object? input, object? checkpoint, int fromVersion);

/// <summary>已擦除的可执行任务定义（存于注册表）。对应 TS <c>AnyTask</c>。</summary>
public sealed record AnyDurableTask
{
    public required string Name { get; init; }

    public required int Version { get; init; }

    /// <summary>擦除的初值工厂（入参为任务输入）。</summary>
    public required Func<object?, object?> Initial { get; init; }

    /// <summary>阶段名 → 擦除的处理器对象。</summary>
    public required IReadOnlyDictionary<string, object?> Phases { get; init; }

    /// <summary>擦除的 abort 处理器。</summary>
    public object? Abort { get; init; }

    /// <summary>擦除的迁移委托。</summary>
    public object? Migrate { get; init; }

    /// <summary>声明的钩子处理器映射。</summary>
    public object? Hooks { get; init; }

    /// <summary>从类型化任务擦除。</summary>
    public static AnyDurableTask From<TInput, TState, TResult>(DurableTask<TInput, TState, TResult> task)
        where TState : class
    {
        var d = task.Definition;
        return new AnyDurableTask
        {
            Name = d.Name,
            Version = d.Version,
            Initial = input => d.Initial(input is TInput typed ? typed : default),
            Phases = (IReadOnlyDictionary<string, object?>?)d.Phases ?? new Dictionary<string, object?>(),
            Abort = d.Abort,
            // 擦除的迁移委托必须以 <see cref="ErasedMigrate"/> 形状承载（无迁移为 null）。
            Migrate = d.Migrate,
            Hooks = d.Hooks,
        };
    }
}

/// <summary>一次请求准备的系统提示段渲染输入。对应 TS <c>PromptInput</c>。</summary>
public sealed record PromptInput
{
    public required ConversationId ConversationId { get; init; }

    /// <summary>请求的解析；<c>Agent.Tools</c> 是本请求提供的工具。</summary>
    public required Agent Agent { get; init; }

    /// <summary>由 <see cref="HarnessOptions.EnvFactory"/> 为本次准备构建；无环境为 undefined。</summary>
    public IExecutionEnv? Env { get; init; }

    /// <summary>重放活动转录后已生效的段。</summary>
    public required IReadOnlyDictionary<string, string> Shown { get; init; }

    /// <summary>已提交文档读取。</summary>
    public required IDocumentReader Read { get; init; }
}

/// <summary>一个系统提示段；agent 的段按顺序在每次请求前渲染。对应 TS <c>PromptSection</c>。</summary>
public interface IPromptSection
{
    string Key { get; }

    /// <summary>渲染；undefined 表示本请求跳过该段。</summary>
    Task<string?> RenderAsync(PromptInput input, Context context);

    /// <summary>缺省 true：文本包裹为 <c>&lt;key&gt;…&lt;/key&gt;</c>。</summary>
    bool? Tag { get; }
}

/// <summary>由 <c>hook()</c> 构建；按名称匹配任务。对应 TS <c>HookRegistration</c>。</summary>
public sealed record HookRegistration(string Task, object Handlers);

/// <summary>
/// 由 <c>wrapTool()</c> / <c>wrapSection()</c> 构建；以名称为目标的纯包装。对应 TS <c>Wrap</c>。
/// </summary>
public abstract record Wrap
{
    public sealed record Tool(string Name, Func<IToolRegistration, IToolRegistration> Wrap) : Wrap;

    public sealed record Section(string Key, Func<IPromptSection, IPromptSection> Wrap) : Wrap;
}

/// <summary>命名的代码包；安装进注册表并按名称被对话选择。对应 TS <c>Extension</c>。</summary>
public interface IExtension
{
    string Name { get; }

    IReadOnlyList<IToolRegistration>? Tools { get; }

    IReadOnlyList<IPromptSection>? Sections { get; }

    IReadOnlyList<HookRegistration>? Hooks { get; }

    /// <summary>本扩展被选择处按序应用。</summary>
    IReadOnlyList<Wrap>? Wraps { get; }

    /// <summary>按名称为每个任务解析，无论哪个对话选择本扩展。</summary>
    IReadOnlyList<AnyDurableTask>? Tasks { get; }
}

/// <summary>一次已发布注册表状态的不可变视图。对应 TS <c>RegistrySnapshot</c>。</summary>
public interface IRegistrySnapshot
{
    IReadOnlyList<IExtension> Installed();

    IExtension? Extension(string name);

    /// <summary>每个已安装工具与其扩展，按安装顺序。名称可跨扩展重复。</summary>
    IReadOnlyList<(IExtension Extension, IToolRegistration Tool)> Tools();

    IReadOnlyList<(IExtension Extension, IPromptSection Section)> Sections();

    /// <summary>内建与已安装的任务定义。</summary>
    IReadOnlyList<AnyDurableTask> Tasks();

    AnyDurableTask? Task(string name);
}

/// <summary>Harness 消费的注册表读侧。对应 TS <c>RegistryReader</c>。</summary>
public interface IRegistryReader
{
    /// <summary>整个当前注册表的不可变视图。</summary>
    IRegistrySnapshot Snapshot();

    /// <summary>每次发布后同步调用；唤醒调度器重估被阻塞的任务。返回退订。</summary>
    IDisposable Subscribe(Action listener);
}

/// <summary>应用拥有的扩展注册表。对应 TS <c>Registry</c>。</summary>
public interface IRegistry : IRegistryReader
{
    /// <summary>安装 <paramref name="extension"/>，或就地替换同名已安装扩展。立即发布。</summary>
    void Install(IExtension extension);

    /// <summary>移除名为 <paramref name="extension"/>.Name 的已安装扩展（无论对象）。之后可再安装。</summary>
    void Uninstall(IExtension extension);
}

/// <summary>一个对话的存储选择；名称而非对象。未设字段跟随宿主。对应 TS <c>AgentState</c>。</summary>
public sealed record AgentState
{
    public ModelRef? Model { get; init; }

    public ThinkingLevel? ThinkingLevel { get; init; }

    /// <summary>数组：恰好选择这些扩展（按序）。对象：编辑宿主默认选择。</summary>
    public ExtensionSelection? Extensions { get; init; }

    /// <summary>过滤所选扩展的工具；数组：恰好提供这些（按序）。</summary>
    public ToolSelection? Tools { get; init; }

    /// <summary>在每个扩展段之后渲染，作为段 <c>instructions</c>。</summary>
    public string? Instructions { get; init; }

    /// <summary>环境文件系统内的目录，传给 <see cref="HarnessOptions.EnvFactory"/>。</summary>
    public string? Cwd { get; init; }

    /// <summary>一次运行允许的工具轮数上限；达到即像失败一样结束该运行。对应 TS <c>maxTurns</c>。</summary>
    public long? MaxTurns { get; init; }

    /// <summary>本会话覆盖 harness 的压缩设置（v1.5.1 #11771 / TS <c>AgentState.compaction</c>）。</summary>
    public CompactionSettings? Compaction { get; init; }

    /// <summary>扩展选择：数组或 {add, remove} 对象。</summary>
    public sealed record ExtensionSelection
    {
        public IReadOnlyList<string>? Exact { get; init; }

        public IReadOnlyList<string>? Add { get; init; }

        public IReadOnlyList<string>? Remove { get; init; }
    }

    /// <summary>工具选择：数组或 {remove} 对象。</summary>
    public sealed record ToolSelection
    {
        public IReadOnlyList<string>? Exact { get; init; }

        public IReadOnlyList<string>? Remove { get; init; }
    }
}

/// <summary>
/// 对 <c>pi.agent</c> 的变更：给定字段替换存储值，<c>ClearX</c> 清除。对应 TS <c>AgentChange</c>
/// （TS 以 null 表示清除；C# 无隐式 null 语义，用显式清除标记）。
/// </summary>
public sealed record AgentChange
{
    public ModelRef? Model { get; init; }

    public bool ClearModel { get; init; }

    public ThinkingLevel? ThinkingLevel { get; init; }

    public bool ClearThinkingLevel { get; init; }

    public ExtensionChange? Extensions { get; init; }

    public bool ClearExtensions { get; init; }

    public ToolChange? Tools { get; init; }

    public bool ClearTools { get; init; }

    public string? Instructions { get; init; }

    public bool ClearInstructions { get; init; }

    public string? Cwd { get; init; }

    public bool ClearCwd { get; init; }

    /// <summary>工具轮数上限；必须 ≥ 1。对应 TS <c>maxTurns</c>。</summary>
    public long? MaxTurns { get; init; }

    public bool ClearMaxTurns { get; init; }

    /// <summary>整体替换本会话压缩设置；token 字段必须 ≥ 0（v1.5.1 #11771）。</summary>
    public CompactionSettings? Compaction { get; init; }

    public bool ClearCompaction { get; init; }

    /// <summary>扩展对象或 {add, remove} 的变更载荷。</summary>
    public sealed record ExtensionChange
    {
        public IReadOnlyList<IExtension>? Exact { get; init; }

        public IReadOnlyList<IExtension>? Add { get; init; }

        public IReadOnlyList<IExtension>? Remove { get; init; }
    }

    /// <summary>工具对象或 {remove} 的变更载荷。</summary>
    public sealed record ToolChange
    {
        public IReadOnlyList<IToolRegistration>? Exact { get; init; }

        public IReadOnlyList<IToolRegistration>? Remove { get; init; }
    }
}

/// <summary>对照注册表快照与设置解析出的对话 agent。对应 TS <c>Agent</c>。</summary>
public sealed record Agent
{
    public ModelRef? Model { get; init; }

    public required ThinkingLevel ThinkingLevel { get; init; }

    public required IReadOnlyList<IExtension> Extensions { get; init; }

    /// <summary>一个请求提供的工具，按序。</summary>
    public required IReadOnlyList<IToolRegistration> Tools { get; init; }

    /// <summary>扩展段，然后（设置时）<c>instructions</c>。</summary>
    public required IReadOnlyList<IPromptSection> Sections { get; init; }

    public string? Instructions { get; init; }

    public string? Cwd { get; init; }

    /// <summary>一次运行允许的工具轮数上限；null 表示不限。</summary>
    public long? MaxTurns { get; init; }

    /// <summary>本会话覆盖 harness 的压缩设置（v1.5.1 #11771 / TS <c>Agent.compaction</c>）。</summary>
    public CompactionSettings? Compaction { get; init; }
}

/// <summary>对话创建初始化回调：运行于创建提交内。对应 TS <c>ConversationInit</c>。</summary>
public delegate Task ConversationInit(ITx tx, ConversationId conversationId);

/// <summary>对话创建选项。对应 TS <c>ConversationCreateOptions</c>。</summary>
public sealed record ConversationCreateOptions
{
    public required ConversationOwnership Ownership { get; init; }

    /// <summary>在创建钩子拷贝之后、<c>init</c> 之前的创建提交中应用。</summary>
    public AgentChange? Agent { get; init; }

    public ConversationInit? Init { get; init; }
}

/// <summary>精选的 pi-ai 请求选项；缺省字段用 pi-ai 默认。对应 TS <c>ConversationStreamOptions</c>。</summary>
public sealed record ConversationStreamOptions
{
    public object? Transport { get; init; }

    public int? TimeoutMs { get; init; }

    /// <summary>WebSocket 建连/握手超时；流空闲超时仍用 <see cref="TimeoutMs"/>（上游 #10410）。</summary>
    public int? WebsocketConnectTimeoutMs { get; init; }

    /// <summary>基于 token 的 provider 各思考档位的自定义预算（上游 #10410）。</summary>
    public Pi.Ai.Types.ThinkingBudgets? ThinkingBudgets { get; init; }

    /// <summary>单次请求尝试内的 provider/SDK 重试。</summary>
    public int? MaxRetries { get; init; }

    public int? MaxRetryDelayMs { get; init; }

    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    public IReadOnlyDictionary<string, object?>? Metadata { get; init; }

    public string? CacheRetention { get; init; }

    public DeferredOptions? Deferred { get; init; }

    /// <summary>延迟处理选项：布尔或 {window}。</summary>
    public sealed record DeferredOptions
    {
        public bool Enabled { get; init; }

        /// <summary>"15m" / "1h" / "24h"。</summary>
        public string? Window { get; init; }
    }
}

/// <summary>持久化生成尝试重试；pi-ai <c>RetryPolicy</c> 的 JSON 形状。对应 TS <c>ConversationRetryPolicy</c>。</summary>
public sealed record ConversationRetryPolicy
{
    public required bool Enabled { get; init; }

    public required int MaxRetries { get; init; }

    public required int BaseDelayMs { get; init; }

    public int? MaxAgentDelayMs { get; init; }
}

/// <summary>自动压缩阈值（spec §8.7）；手动压缩无视 enabled。对应 TS <c>CompactionPolicy</c>。</summary>
public sealed record CompactionPolicy
{
    /// <summary>阈值与溢出压缩。</summary>
    public required bool Enabled { get; init; }

    /// <summary>为回答保留的空间：超过 contextWindow - reserveTokens 时生成阻塞以压缩。</summary>
    public required long ReserveTokens { get; init; }

    /// <summary>摘要在原文中保留的近期上下文的近似大小。</summary>
    public required long KeepRecentTokens { get; init; }

    /// <summary>后台压缩在阻塞阈值之下 backgroundTokens 处启动；0 禁用。</summary>
    public required long BackgroundTokens { get; init; }

    /// <summary>
    /// 按模型覆盖压缩设置，键是精确的 <c>"provider/modelId"</c>；每个字段覆盖全局值，缺省字段沿用。
    /// 一个 harness 因此可以同时服务小窗口与大窗口模型。TS <c>settings.compaction.modelOverrides</c>。
    /// </summary>
    public IReadOnlyDictionary<string, CompactionPolicyOverride>? ModelOverrides { get; init; }

    /// <summary>
    /// 该模型、该会话适用的策略，逐字段分层解析（v1.5.1 #11771 / TS
    /// <c>compactionPolicy(settings, model, conversation)</c>）：会话的 model override，
    /// 然后 harness 的 model override，然后会话自身字段，然后 harness 全局策略；
    /// 模型专属值胜过一般值，会话胜过同层的 harness。例外：会话自身的
    /// <c>enabled: false</c> 也胜过 harness 的 model override——关闭某会话的压缩不依赖模型。
    /// 调用方在「阈值判定、溢出恢复、压缩取范围」三处都要用它，而不是直接用全局策略。
    /// 未传 <paramref name="conversation"/> 时保持旧行为（仅 harness 的 model override）。
    /// </summary>
    public CompactionPolicy ForModel(ModelRef? model, CompactionSettings? conversation = null)
    {
        var key = model is null ? null : $"{model.Provider}/{model.ModelId}";
        CompactionPolicyOverride? harnessOverride =
            key is not null && ModelOverrides is not null
            && ModelOverrides.TryGetValue(key, out var entry) ? entry : null;
        CompactionPolicyOverride? conversationModel =
            key is not null && conversation?.ModelOverrides is not null
            && conversation.ModelOverrides.TryGetValue(key, out var convEntry) ? convEntry : null;

        if (conversation is null)
        {
            if (harnessOverride is null)
            {
                return this;
            }

            return new CompactionPolicy
            {
                Enabled = harnessOverride.Enabled ?? Enabled,
                ReserveTokens = harnessOverride.ReserveTokens ?? ReserveTokens,
                KeepRecentTokens = harnessOverride.KeepRecentTokens ?? KeepRecentTokens,
                BackgroundTokens = harnessOverride.BackgroundTokens ?? BackgroundTokens,
            };
        }

        // layers：会话 model override → harness model override → 会话自身字段。
        var layers = new[] { conversationModel, harnessOverride, (CompactionPolicyOverride?)conversation };

        bool FieldEnabled(bool harness)
        {
            foreach (var layer in layers)
            {
                if (layer?.Enabled is { } value) return value;
            }

            return harness;
        }

        long FieldLong(Func<CompactionPolicyOverride, long?> pick, long harness)
        {
            foreach (var layer in layers)
            {
                if (layer is not null && pick(layer) is { } value) return value;
            }

            return harness;
        }

        return new CompactionPolicy
        {
            Enabled = conversationModel?.Enabled
                      ?? (conversation.Enabled == false ? false : FieldEnabled(Enabled)),
            ReserveTokens = FieldLong(layer => layer.ReserveTokens, ReserveTokens),
            KeepRecentTokens = FieldLong(layer => layer.KeepRecentTokens, KeepRecentTokens),
            BackgroundTokens = FieldLong(layer => layer.BackgroundTokens, BackgroundTokens),
        };
    }
}

/// <summary>
/// <see cref="CompactionPolicy.ModelOverrides"/> 的一个条目：只写要覆盖的字段。
/// 对应 TS <c>Partial&lt;CompactionPolicy&gt;</c>。
/// </summary>
public record CompactionPolicyOverride
{
    public bool? Enabled { get; init; }

    public long? ReserveTokens { get; init; }

    public long? KeepRecentTokens { get; init; }

    public long? BackgroundTokens { get; init; }
}

/// <summary>
/// 一个会话的压缩设置，覆盖 harness 的设置（v1.5.1 #11771 / TS <c>CompactionSettings</c>）。
/// 自身即一层 <see cref="CompactionPolicyOverride"/>（一般字段），另带按精确
/// <c>"provider/modelId"</c> 键控的 <see cref="ModelOverrides"/>。
/// 由 <c>configure({ compaction })</c> 存入 <c>pi.agent</c>，任务子会话与 fork 继承。
/// </summary>
public sealed record CompactionSettings : CompactionPolicyOverride
{
    public IReadOnlyDictionary<string, CompactionPolicyOverride>? ModelOverrides { get; init; }
}

/// <summary>运行进度提交频率。对应 TS <c>ProgressPolicy</c>。</summary>
public sealed record ProgressPolicy
{
    /// <summary>生成中答案的提交之间的最小停顿。</summary>
    public required int PartialIntervalMs { get; init; }

    /// <summary>运行中工具输出的提交之间的最小停顿；大提交按其大小成比例停顿。</summary>
    public required int OutputIntervalMs { get; init; }

    /// <summary>延迟提交最迟多久落盘；缺省 1000ms。对应 TS <c>settings.progress.persistWithinMs</c>。</summary>
    public int? PersistWithinMs { get; init; }
}

/// <summary>压缩的原因：<c>compact()</c>、生成准备中的阈值、或上下文溢出。对应 TS <c>CompactionReason</c>。</summary>
[JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CompactionReason>))]
public enum CompactionReason
{
    Manual,
    Threshold,
    Overflow,
}

/// <summary>
/// 阻塞式压缩摘要的 entryId，或对话自有压缩的摘要写入的 submissionId；
/// 无压缩内容时两者皆缺省。对应 TS <c>CompactionResult</c>。
/// </summary>
public sealed record CompactionResult
{
    public EntryId? EntryId { get; init; }

    public SubmissionId? SubmissionId { get; init; }
}

/// <summary>上报所指的任务。对应 TS <c>ReportTask</c>。</summary>
public sealed record ReportTask
{
    public required TaskId<object?> Id { get; init; }

    /// <summary>任务注册名。</summary>
    public required string Kind { get; init; }

    public required ConversationId ConversationId { get; init; }
}

/// <summary>
/// 可能抛出的宿主回调名（<see cref="HarnessOptions"/> 的字段名）。对应 TS <c>HostCallback</c>。
/// </summary>
public static class HostCallbacks
{
    public const string Now = "now";

    public const string Settings = "settings";

    public const string Registry = "registry";

    public const string Env = "env";

    public const string Models = "models";

    public const string SetTimer = "setTimer";

    public const string OnWake = "onWake";
}

/// <summary><see cref="ReportInfo.TaskFaulted"/> 与 <see cref="ReportInfo.TaskOutdated"/> 的原因值。</summary>
public static class ReportReasons
{
    /// <summary>阶段抛出。</summary>
    public const string Threw = "threw";

    /// <summary>abort 处理器连续被切断 <c>settings.restartLimit</c> 次。</summary>
    public const string RestartLimit = "restart_limit";

    /// <summary>任务的定义被卸载。</summary>
    public const string MissingTask = "missing_task";

    /// <summary>替换定义接手不了其状态。</summary>
    public const string IncompatibleTask = "incompatible_task";
}

/// <summary>
/// 一次上报到 <see cref="HarnessOptions.OnReport"/> 的内容。带 <see cref="ExtensionError"/> 处的扩展名（若有）
/// 指出失败代码所属的扩展；任务自身代码的失败带安装其定义的扩展。对应 TS <c>ReportInfo</c>。
/// </summary>
public abstract record ReportInfo
{
    private ReportInfo()
    {
    }

    /// <summary>错误使 Session 失败并关闭：Storage 错误，通常是平台重置。</summary>
    public sealed record SessionFailed : ReportInfo;

    /// <summary>任务以 <c>faulted</c> 结束：阶段抛出，或它的 abort 处理器（或扩展自有种类的阶段）被切断
    /// <c>restartLimit</c> 次。</summary>
    public sealed record TaskFaulted(ReportTask Task, string Reason, string? Extension = null) : ReportInfo;

    /// <summary>
    /// 崩溃结束了任务：内建任务（工具调用、压缩、生成）在被连续打断 <c>settings.restartLimit</c> 次后自己收场
    /// （<c>restart_limit</c>），或一次运行因宿主在模型回答期间反复停止而以 <c>interrupted</c> 结束。
    /// <paramref name="Restarts"/> 是它收场时的重启计数。对应 TS <c>task_interrupted</c>。
    /// </summary>
    public sealed record TaskInterrupted(ReportTask Task, string Reason, int Restarts, string? Extension = null)
        : ReportInfo;

    /// <summary>任务的存储状态无法迁移；它在注册表变化前一直阻塞。</summary>
    public sealed record MigrationFailed(ReportTask Task, string? Extension = null) : ReportInfo;

    /// <summary>运行中的任务继续按旧定义运行，而该定义已被卸载或替换成接手不了的版本。</summary>
    public sealed record TaskOutdated(ReportTask Task, string Reason, string? Extension = null) : ReportInfo;

    /// <summary>任务自己的 <c>runtime.Report()</c>，或运行它时的失败。</summary>
    public sealed record TaskError(ReportTask Task, string? Extension = null) : ReportInfo;

    /// <summary>钩子、提示段、包装或工具的结构化输出非法；带运行它的任务，或（任务之外）解析 agent 的对话。</summary>
    public sealed record ExtensionError(
        string? Extension = null, ReportTask? Task = null, ConversationId? ConversationId = null) : ReportInfo;

    /// <summary>宿主回调抛出；带调用它的任务（若有）。</summary>
    public sealed record HostError(string Callback, ReportTask? Task = null) : ReportInfo;

    /// <summary>提交、关闭、watch、视图或文档监听器抛出。</summary>
    public sealed record ListenerError : ReportInfo;
}

/// <summary>
/// 任务的 <c>runtime.Report()</c> 所指代码不属于任务自身时的来源：某个扩展，或某个宿主回调。
/// 对应 TS <c>ReportFrom</c>。
/// </summary>
public abstract record ReportFrom
{
    private ReportFrom()
    {
    }

    public sealed record FromExtension(string? Extension) : ReportFrom;

    public sealed record FromHost(string Callback) : ReportFrom;
}

/// <summary>
/// Harness 级运行策略。每次解析都读取且从不拷贝；getter 亦可。同步：一些读取器运行在 Session 线上。
/// 对应 TS <c>HarnessSettings</c>。
/// </summary>
public sealed record HarnessSettings
{
    /// <summary>缺省扩展选择；缺省：每个已安装扩展，按安装顺序。</summary>
    public IReadOnlyList<IExtension>? Extensions { get; init; }

    public ConversationStreamOptions? Stream { get; init; }

    public ConversationRetryPolicy? Retry { get; init; }

    public CompactionPolicy? Compaction { get; init; }

    public ProgressPolicy? Progress { get; init; }

    public ToolExecutionMode? ToolExecution { get; init; }

    public QueueMode? SteeringMode { get; init; }

    public QueueMode? FollowUpMode { get; init; }

    /// <summary>空闲对话保留最近上下文读取的时长；0 表示进入空闲时立即丢弃。对应 TS <c>contextRetentionMs</c>。</summary>
    public double? ContextRetentionMs { get; init; }

    /// <summary>
    /// 已缓存文档在没有观察者时，多久没被读写就从缓存里驱逐（下次访问从 Storage 重载）；
    /// <c>0</c> 表示用完即弃，<see cref="double.PositiveInfinity"/> 表示永不驱逐；非毫秒数按缺省十分钟。
    /// 对应 TS <c>HarnessSettings.documentRetentionMs</c>。
    /// </summary>
    public double? DocumentRetentionMs { get; init; }

    /// <summary>
    /// 失败的运行（<c>model_error</c>、<c>no_model</c>）对它后面排队的输入做什么：<c>keep</c> 留在队列里等下一个
    /// 输入或排队的写入，<c>continue</c> 如同一次回答那样用它启动下一个运行，<c>withdraw</c> 以 reason
    /// <c>run_failed</c> 结算为 unanswered。缺省 <see cref="Harness.AfterFailedRun.Keep"/>。
    /// 对应 TS <c>HarnessSettings.afterFailedRun</c>。
    /// </summary>
    public AfterFailedRun? AfterFailedRun { get; init; }

    /// <summary>
    /// 一个任务连续被崩溃、驱逐或重置切断多少次（关闭不计）后不再重跑而是结束：工具调用以错误结果结束，
    /// 压缩失败写进 <c>pi.live.compactionFailure</c>，运行以 <c>pi.live.runFailure</c> 的 <c>restart_limit</c> 结束，
    /// 其他任务以 <c>faulted</c> 结束（detail 为 <c>{ reason: "restart_limit" }</c>）。生成在请求或轮询途中被
    /// 宿主切断的，先按 <c>retry</c> 记一次失败尝试；只有这次记账本身反复被切断才由上限收场。默认 5；
    /// <see cref="int.MaxValue"/> 表示从不为重启结束任务（对应 TS 的 <c>Infinity</c>）。
    /// 对应 TS <c>HarnessSettings.restartLimit</c>。
    /// </summary>
    public int? RestartLimit { get; init; }
}

/// <summary>已解析设置：每个字段都有其内建默认值，对象字段合并。对应 TS <c>Settings</c>。</summary>
public sealed record Settings
{
    /// <summary>缺省：每个已安装扩展，按安装顺序。</summary>
    public IReadOnlyList<IExtension>? Extensions { get; init; }

    public required ConversationStreamOptions Stream { get; init; }

    public required ConversationRetryPolicy Retry { get; init; }

    public required CompactionPolicy Compaction { get; init; }

    public required ProgressPolicy Progress { get; init; }

    public required ToolExecutionMode ToolExecution { get; init; }

    public required QueueMode SteeringMode { get; init; }

    public required QueueMode FollowUpMode { get; init; }

    /// <summary>空闲对话缓存上下文读取的毫秒数。对应 TS <c>Settings.contextRetentionMs</c>。</summary>
    public required double ContextRetentionMs { get; init; }

    /// <summary>已解析的文档缓存保留时长（毫秒，可能为 <see cref="double.PositiveInfinity"/>）。</summary>
    public required double DocumentRetentionMs { get; init; }

    /// <summary>
    /// 失败的运行对其后排队输入的策略。对应 TS <c>Settings.afterFailedRun</c>。
    /// 「失败」包括没有可回答内容的结算（<c>nothing_to_answer</c>：上下文末尾不是用户消息或工具结果），
    /// 它按与抛出失败相同的方式处理排队项。
    /// </summary>
    public required AfterFailedRun AfterFailedRun { get; init; }

    /// <summary>已解析的重启上限（≥ 1）。对应 TS <c>Settings.restartLimit</c>。</summary>
    public required int RestartLimit { get; init; }
}

/// <summary>
/// 失败的运行对它后面排队的输入做什么（<see cref="HarnessSettings.AfterFailedRun"/>）。
/// 对应 TS <c>AfterFailedRun</c>。运行以 <c>nothing_to_answer</c> 结算同属此列：它没有答案，
/// 排队项按这里的选择处理，而不是被静默卡住。
/// </summary>
public enum AfterFailedRun
{
    /// <summary>留在队列里，直到下一个输入或排队的写入。缺省。</summary>
    Keep,

    /// <summary>用它启动下一个运行，如同一次回答。</summary>
    Continue,

    /// <summary>以 reason <c>run_failed</c> 结算为 unanswered。</summary>
    Withdraw,
}

/// <summary><see cref="HarnessOptions.EnvFactory"/> 为其构建环境。对应 TS <c>EnvTarget</c>。</summary>
public sealed record EnvTarget
{
    public required ConversationId ConversationId { get; init; }

    /// <summary>对话的 agent <c>cwd</c>。</summary>
    public string? Cwd { get; init; }

    public required IDocumentReader Read { get; init; }
}

/// <summary>Harness 选项。对应 TS <c>HarnessOptions</c>。</summary>
public sealed record HarnessOptions
{
    /// <summary>生成使用的 pi-ai 模型访问。</summary>
    public required Models Models { get; init; }

    /// <summary>
    /// 请求身份，逐字段覆盖 <see cref="Harness.DefaultIdentity"/> 后被套到 <see cref="Models"/> 上。
    /// 对应 TS <c>HarnessOptions.identity</c>。
    /// </summary>
    public Pi.Ai.Utils.ClientIdentity? Identity { get; init; }

    public required IRegistryReader Registry { get; init; }

    /// <summary>
    /// 遥测上下文；给定时上报计数与（后续批次的）phase span 落到它上面。对应 TS <c>HarnessOptions.telemetry</c>。
    /// </summary>
    public Pi.Telemetry.ITelemetryContext? Telemetry { get; init; }

    public HarnessSettings? Settings { get; init; }

    /// <summary>
    /// 活的设置来源（每次解析时调用）；给定时优先于 <see cref="Settings"/>。对应 TS 中
    /// <c>options.settings</c> 被宿主原地改动后每次决策重新读取的语义。
    /// </summary>
    public Func<HarnessSettings?>? SettingsSource { get; init; }

    /// <summary>
    /// 每次使用时构建对话环境。从不在 Session 线上调用；可为异步。
    /// 对应 TS <c>env?: (target, context) => ExecutionEnv | undefined | Promise&lt;…&gt;</c>。
    /// </summary>
    public Func<EnvTarget, Context, Task<IExecutionEnv?>>? EnvFactory { get; init; }

    /// <summary>
    /// 运行于每个创建或 fork 对话的提交（含裸 <c>tx.createConversation()</c>），在内建 <c>pi.*</c>
    /// 文档之后、便捷应用 <c>agent</c> 与 <c>init</c> 之前。fork 已有其拷贝。表读抛
    /// <see cref="ReadAfterWrite"/>；抛出使创建提交失败。
    /// </summary>
    public Func<ITx, ConversationRecord, Task>? ConversationCreated { get; init; }

    public Func<long>? Now { get; init; }

    /// <summary>
    /// 布设 Harness 用到的每个定时器：为进度提交调速、释放空闲内存（<see cref="TimerOptions.Background"/>），
    /// 在没有 <see cref="OnWake"/> 时恢复睡眠任务，以及 <c>ITaskRuntime.SetTimer()</c> 的定时器。
    /// 缺省为 <see cref="System.Threading.Timer"/>。测试可传假定时器；宿主可以让本应休眠的进程不挂定时器。
    /// 对应 TS <c>HarnessOptions.setTimer</c>。
    /// </summary>
    public SetTimer? SetTimer { get; init; }

    /// <summary>
    /// 由宿主唤醒进程来恢复睡眠任务，而不是靠 <see cref="SetTimer"/> 的定时器。没有它时，调度运行期间保持进程存活的
    /// 定时器在到点时恢复睡眠任务；有它时 Harness 不为睡眠任务布设任何定时器，而是在打开之后、以及
    /// <c>Harness.Wake()</c> 变化时调用它，由宿主布设自己的唤醒（例如 Durable Object alarm）并在触发时调用
    /// <c>Resume()</c>。在 Session 线之外调用；它可以调用 <c>Wake()</c> 与 <c>Resume()</c>，且不得阻塞。
    /// 抛出会被上报并忽略。对应 TS <c>HarnessOptions.onWake</c>。
    /// </summary>
    public Action<Wake>? OnWake { get; init; }

    /// <summary>
    /// 接收不使调用操作失败的扩展失败，附带说明其来源的 <see cref="ReportInfo"/>。不得抛出。
    /// 对应 TS <c>HarnessOptions.onReport</c>。
    /// </summary>
    public Action<Exception, ReportInfo>? OnReport { get; init; }

    /// <summary>
    /// 只读打开：把本 Session 当作另一个进程在驱动的副本来看，例如只做展示的同步副本。打开时不恢复任何东西——
    /// <c>running</c> 任务保持已提交的样子；任何带写的提交在到达 Storage 之前以 <see cref="ReadOnlySession"/> 拒绝，
    /// <c>Resume()</c> 与所有会启用调度的调用同样拒绝，而读取与 watch 仍可用；<c>Wake()</c> 恒为非活跃，
    /// <c>OnWake</c> 从不被调用。要写就以不带该开关的方式重开。对应 TS <c>HarnessOptions.readOnly</c>。
    /// </summary>
    public bool ReadOnly { get; init; }
}

/// <summary>
/// Session 下一次需要运行中的进程的时刻（<c>Harness.Wake()</c>）。<see cref="Active"/>：有任务现在就能跑或正在跑，
/// 因此死掉的进程必须尽快被再次唤醒（例如恢复 alarm）。<see cref="At"/>：尚未到点的最早睡眠（若有）。
/// 两者都不时为 null：在提交新工作之前不需要进程。缺少定义或不可迁移而阻塞的任务、<c>completing</c> 任务、
/// 以及等待存活任务的等待都不计入；它们所等的那个工作才计入。
/// 对应 TS <c>Wake</c>。
/// </summary>
public sealed record Wake
{
    public required bool Active { get; init; }

    public long? At { get; init; }
}

/// <summary>存活任务及当前注册表下调度器将如何对待它。对应 TS <c>TaskInspection</c>。</summary>
public abstract record TaskInspection
{
    public required TaskRecord Record { get; init; }

    /// <summary>一次调用处于活跃状态。</summary>
    public sealed record Running : TaskInspection;

    /// <summary>下一调度轮保留它；定义更新且带 migrate 时 migrates。</summary>
    public sealed record Ready(bool Migrates) : TaskInspection;

    /// <summary>
    /// 等待这些存活任务：<c>on</code> 的存活部分，或（标记中止时）其存活的普通自有工作——
    /// 必须先于其 abort 处理器结束。
    /// </summary>
    public sealed record Waiting(IReadOnlyList<TaskId<object?>> On) : TaskInspection;

    /// <summary>睡到 Harness 时钟到达 <paramref name="Until"/>。</summary>
    /// <summary>睡到 <see cref="Until"/>，或只等信号（Until 为 null）。对应 TS <c>{ kind: "sleeping"; until?: number }</c>。</summary>
    public sealed record Sleeping(long? Until) : TaskInspection;

    /// <summary>结果保持到其普通自有工作排空。</summary>
    public sealed record Completing : TaskInspection;

    /// <summary>
    /// 它在这里不能运行：没有注册的定义能接手（<c>missing_task</c> / <c>task_too_old</c> /
    /// <c>migration_failed</c>，中止它将以 orphaned 结算）。
    /// </summary>
    public sealed record Blocked(string Reason, object? Error = null) : TaskInspection;
}

/// <summary>存活工作的时点视图：未完成任务与提交，读于 Session 线。对应 TS <c>HarnessInspection</c>。</summary>
public sealed record HarnessInspection
{
    /// <summary>"paused" / "running" / "closing"。</summary>
    public required string Scheduling { get; init; }

    public required IReadOnlyList<TaskInspection> Tasks { get; init; }

    /// <summary>排队与已放置的提交，按 ID 序。</summary>
    public required IReadOnlyList<SubmissionRecord> Submissions { get; init; }
}

/// <summary>原始活动转录与派生的模型上下文。对应 TS <c>ContextView</c>。</summary>
public sealed record ContextView
{
    /// <summary>最新适用的 head 标记，若有。</summary>
    public EntryRecord? Head { get; init; }

    /// <summary>原始活动条目：head 标记 + 其 head 到尾部的非 head 条目。</summary>
    public required IReadOnlyList<EntryRecord> Entries { get; init; }

    /// <summary>按条目：编辑与排除停止原因之后、工具结果排序之前的模型消息。</summary>
    public required IReadOnlyList<IReadOnlyList<ChatMessage>> Contributions { get; init; }

    /// <summary>下一次 provider 请求的模型上下文。</summary>
    public required IReadOnlyList<ChatMessage> Messages { get; init; }
}

/// <summary>绑定到返回它的 Harness 的无状态对话句柄。按 <c>Id</c> 比较。对应 TS <c>Conversation</c>。</summary>
public interface IConversation
{
    ConversationId Id { get; }

    /// <summary>以当前注册表快照与设置解析。</summary>
    Task<Agent> AgentAsync(Context context);

    /// <summary>独立提交中的 <c>configure()</c>。</summary>
    Task ConfigureAsync(AgentChange change, Context context);

    /// <summary>
    /// 持久受理用户输入或被动条目写入。忙碌或有排队项的对话将其排入 <c>pi.inbox</c>；
    /// <c>whenBusy: "reject"</c> 以 <c>ConversationBusy</c> 拒绝且不写任何内容。
    /// </summary>
    Task<ISubmission> SubmitAsync(SubmissionDraft submission, Context context);

    /// <summary>
    /// 在调用方的提交 <paramref name="tx"/> 内受理一次提交（规则同 <see cref="SubmitAsync(SubmissionDraft, Context)"/>），
    /// 返回它的 ID：受理随该提交一起存储，或者一起丢掉。必须在这次提交的首次表写之前调用，否则抛
    /// <see cref="ReadAfterWrite"/>；文档在它前后读写都可以。别在回调里调 Harness 的读，它们会等这条线。
    /// 对应 TS <c>Conversation.submit(tx, draft)</c>。
    /// </summary>
    Task<SubmissionId> SubmitAsync(ITx tx, SubmissionDraft submission);

    /// <summary>
    /// 受理开启新上下文的 <c>pi.reset</c> 条目写入；给定 handoff 时作为用户消息携带。
    /// 受理后完成；忙碌时置于下一边界。
    /// </summary>
    Task ResetAsync(string? handoff, Context context);

    /// <summary>
    /// 受理手动压缩任务并返回其 ID。它在对话继续工作的同时摘要，并经写提交放置摘要：
    /// 空闲时立即，否则在下一边界（spec §8.7）。
    /// </summary>
    Task<TaskId<CompactionResult>> CompactAsync(string? instructions, Context context);

    /// <summary>Session 提交，其 <c>tx.createTask()</c> 缺省为本对话。</summary>
    Task<T> CommitAsync<T>(Func<ITx, Task<T>> change, Context context);

    Task<ContextView> ContextAsync(Context context);

    /// <summary>本对话的 fork 感知历史（最新在前）。</summary>
    Task<Page<EntryRecord>> EntriesAsync(
        EntryQuery query, int limit, IReadOnlyDictionary<string, object?>? cursor, Context context);

    Task<IConversation> ForkAsync(EntryId at, ConversationCreateOptions options, Context context);

    /// <summary>
    /// 撤回排队输入（排队写入保留）、标记普通属主范围的每个存活非后台任务、发信号，
    /// 并在范围空闲时完成。除非设置 background，后台子树存活。
    /// </summary>
    Task AbortAsync(Context context, ConversationAbortOptions? options = null);

    /// <summary>
    /// 普通属主范围没有存活非后台任务时完成：本对话与其非后台任务（传递地）拥有的对话。
    /// </summary>
    Task WaitForIdleAsync(Context context);

    /// <summary>
    /// 结构视图作为有界待发帧的序列化精确帧 watch；取消 <paramref name="context"/> 使其停止。
    /// 对应 TS <c>watch()</c> / <c>ConversationWatch = WatchHandle&lt;ConversationView&gt;</c>。
    /// </summary>
    /// <param name="window">这个观察者持有的窗口；缺省最新的 50 个条目（spec §9.3）。</param>
    Task<CommittedWatch<ConversationView>> WatchAsync(Context context, ConversationWindow? window = null);
}

/// <summary>一个 Session 上的持久 agent harness。对应 TS <c>Harness</c>。</summary>
public interface IHarness : ISession
{
    /// <summary>
    /// 启用任务调度。幂等；close 后抛出。索取进度的调用也会启用：
    /// <c>submit()</c>、<c>compact()</c>、<c>abort()</c>、<c>wait()</c>、<c>waitForTask()</c>、
    /// <c>waitForIdle()</c> 等；只读查看器不会。
    /// </summary>
    void Resume();

    /// <summary>
    /// 本 Session 下一次需要运行中进程的时刻，读自调度器内存：有任务现在就能跑或正在跑时 <see cref="Wake.Active"/>，
    /// 否则给出最早睡眠的时刻。调度暂停时也作答。自行唤醒进程的宿主（例如 Durable Object alarm）据此布设唤醒，
    /// 并在被唤醒时调用 <c>Resume()</c>；见 <see cref="HarnessOptions.OnWake"/>。
    /// </summary>
    Wake Wake();

    /// <summary>返回保留的根对话；缺省时以 agent 与 init 在一次提交中创建。</summary>
    Task<IConversation> RootAsync(Context context, AgentChange? agent = null, ConversationInit? init = null);

    Task<IConversation?> ConversationAsync(ConversationId id, Context context);

    Task<IConversation> CreateConversationAsync(ConversationCreateOptions options, Context context);

    Task<TaskRecord?> GetTaskAsync(TaskId<object?> id, Context context);

    /// <summary>存活任务与未结算提交。不写任何内容，不运行任务代码。</summary>
    Task<HarnessInspection> InspectAsync(Context context);

    /// <summary>重新获取提交，例如重开后。</summary>
    Task<ISubmission?> SubmissionAsync(SubmissionId id, Context context);

    /// <summary>未知提交或属于其他对话时 "not_found"。</summary>
    Task<string> AbortSubmissionAsync(SubmissionId id, Context context, ConversationId? conversationId = null);

    /// <summary>
    /// 提交中止标记、发信号并加入活跃运行调用，再调度 abort 调用。定义不能接手的任务以 orphaned 结算。
    /// </summary>
    Task<string> AbortTaskAsync(TaskId<object?> id, Context context);

    /// <summary>
    /// 在一次独立提交里把 <paramref name="value"/> 投递到 <paramref name="taskId"/> 的
    /// <paramref name="token"/> 键 <paramref name="key"/> 上。对应 TS <c>Harness.signal()</c>。
    /// </summary>
    Task<SignalResult> SignalAsync<T>(
        TaskId<object?> taskId, SignalToken<T> token, string key, T value, Context context);

    /// <summary>以终态回执完成；取消 context 只取消本等待。</summary>
    Task<SettledTask> WaitForTaskAsync(TaskId<object?> id, Context context);

    /// <summary>每个无主对话的普通属主范围都没有存活非后台任务时完成。</summary>
    Task WaitForIdleAsync(Context context);

    /// <summary>Session 总计：每个对话的 <c>pi.usage</c> 相加。</summary>
    Task<UsageState> UsageAsync(Context context);

    /// <summary>
    /// 任务图（spec §9.5）的精确帧 watch（JSON 形状）。对应 TS <c>watchTaskGraph()</c>。
    /// </summary>
    Task<CommittedWatch<JsonDict>> WatchTaskGraphAsync(Context context);

    /// <summary>
    /// 任务图的同步观察者：拿到附着之后的每一帧（不折叠），Session 关闭时以 <c>failed</c> 收尾。
    /// 对应 TS <c>observeTaskGraph()</c>（<c>8b0caefc2</c>）。
    /// </summary>
    Task<Observation<JsonDict>> ObserveTaskGraphAsync(
        ISessionObserver<JsonDict> observer, Context context);

    /// <summary>
    /// 对话视图的同步观察者：拿到附着之后的每一帧（不折叠），Session 关闭时以 <c>failed</c> 收尾。
    /// 对应 TS <c>observeConversation()</c>（<c>8b0caefc2</c>）。
    /// </summary>
    Task<Observation<ConversationView>> ObserveConversationAsync(
        ConversationId id,
        ISessionObserver<ConversationView> observer,
        Context context,
        ConversationWindow? window = null);
}

/// <summary>
/// 钩子可用的能力：已提交读取与询问任务的 memo（钩子与任务共享）。对应 TS <c>HookApi</c>。
/// </summary>
public interface IHookApi : IDocumentReader
{
    TaskId<object?> TaskId { get; }

    ConversationId ConversationId { get; }

    Task<object?> MemoAsync(string name, Context context);

    Task<object> MemoAsync(string name, object candidate, Context context);

    /// <summary>任务对话可见的已提交条目，同 <see cref="ITaskRuntime.EntryAsync(EntryId, Context)"/>。</summary>
    Task<EntryRecord?> EntryAsync(EntryId id, Context context);

    /// <summary>条目不存在、不可见或种类不符为 null。</summary>
    Task<TypedEntry<TData>?> EntryAsync<TData>(Entry<TData> token, EntryId id, Context context);

    /// <summary>
    /// 任务对话的已提交原始历史，同 <see cref="ITaskRuntime.EntriesAsync"/>。钩子拿到的是**运行时的**已提交状态，
    /// 所以崩溃后重跑的钩子可能看到更多；区间也可能含别人的条目（展示型写入、压缩摘要、其他任务的条目），按 kind 过滤。
    /// </summary>
    Task<Page<EntryRecord>> EntriesAsync(
        EntryRange range, int limit, IReadOnlyDictionary<string, object?>? cursor, Context context);
}

/// <summary>钩子回调。对应 TS <c>HookResult&lt;T&gt;</code> 的函数形状。</summary>
public delegate Task<T?> HookHandler<TArgs, T>(TArgs args, IHookApi api, Context context);

/// <summary>内建生成任务的钩子。对应 TS <c>GenerationHooks</c>。</summary>
public interface IGenerationHooks
{
    /// <summary>每次请求尝试之前（含恢复）；结果只用于该请求。</summary>
    Task<(IReadOnlyList<ChatMessage> Messages, bool Used)?> BeforeRequest(
        IReadOnlyList<ChatMessage> messages, IHookApi api, Context context);

    /// <summary>
    /// pi-ai 构建出请求体之后、发送之前调用；返回的对象替换该次请求的请求体（null 表示不变）。pi-ai 每次重建请求体都会
    /// 再跑一遍，例如同一次尝试内的重试。请求体是 provider API 自己的格式（<c>Model.Api</c>），所以钩子要先判断 API。
    /// 对应 TS <c>beforeProviderRequest</c>。
    /// </summary>
    Task<System.Text.Json.Nodes.JsonObject?> BeforeProviderRequest(
        ModelSpec model, System.Text.Json.Nodes.JsonObject payload, IHookApi api, Context context);

    /// <summary>每个终态 provider 消息，分类之前。</summary>
    Task AfterResponse(AssistantMessage message, IHookApi api, Context context);

    /// <summary>最终答案；首个 continue 追加用户消息并继续运行。</summary>
    Task<(IReadOnlyList<ContentBlock> Continue, bool ContinueRun)?> OnYield(
        AssistantMessage answer, IHookApi api, Context context);

    /// <summary>一轮每个工具都终态之后；results 是调用顺序中的轮结果条目。</summary>
    Task AfterTools(EntryId assistant, IReadOnlyList<EntryId> results, IHookApi api, Context context);
}

/// <summary>
/// 可选：运行结束后要持久任务的生成钩子。TS 里 <c>afterRun</c> 是可选属性（未声明即不问），C# 用一个独立接口
/// 表达同一件事——只有实现了它的钩子才算「声明了 afterRun」。
/// </summary>
public interface IRunEndHooks
{
    /// <summary>
    /// 运行已回答之后，问它是否有要在运行结束后继续跑的持久任务（<see cref="RunEndTaskRequest"/>）。有则运行的输入
    /// 先结算 done，生成以 <c>finish</c> / <c>drain</c> 阶段把这些任务作为自己的孩子创建并等待；期间
    /// <c>pi.live.run</c> 仍被持有（对话保持忙碌），排队输入等它们终态后才放置。
    /// 对应 TS <c>GenerationHooks.afterRun</c>。
    /// </summary>
    Task<IReadOnlyList<RunEndTaskRequest>?> AfterRun(RunSummary run, IHookApi api, Context context);
}

/// <summary>
/// 一次已回答的运行，交给 <see cref="IRunEndHooks.AfterRun"/>。对应 TS <c>RunSummary</c>。
/// </summary>
public sealed record RunSummary
{
    /// <summary>运行怎么结束的：<c>"answer"</c>（应答）或 <c>"terminate"</c>（工具轮的终止控制）。</summary>
    public required string Reason { get; init; }

    /// <summary>答案条目。</summary>
    public required EntryId Answer { get; init; }

    /// <summary>运行的第一个条目（端口暂以答案代替，见 delta 文档）。</summary>
    public required EntryId First { get; init; }

    /// <summary>运行的最后一个条目（最近的结果、handoff 的重置条目，或答案）。</summary>
    public required EntryId Last { get; init; }
}

/// <summary>
/// 可选：afterTools 钩子要启动的持久任务。对应 TS <c>afterTools</c> 返回 <c>{ tasks }</c>。
/// 任务作为生成的孩子创建并等待；任一以 <c>{ terminate: true }</c> 结束即终止本轮。
/// </summary>
public interface IAfterToolsTaskHooks
{
    Task<IReadOnlyList<RunEndTaskRequest>?> AfterToolsTasks(
        EntryId assistant, IReadOnlyList<EntryId> results, IHookApi api, Context context);
}

/// <summary>
/// 可选：onYield 钩子要启动的持久任务。对应 TS <c>onYield</c> 返回 <c>{ tasks }</c>。
/// 第一个以 <c>{ continue }</c> 结束的任务提供续延；没有则答案成立。
/// </summary>
public interface IOnYieldTaskHooks
{
    Task<IReadOnlyList<RunEndTaskRequest>?> OnYieldTasks(
        AssistantMessage answer, IHookApi api, Context context);
}

/// <summary>
/// <c>afterRun</c> 钩子请求的一个运行结束任务。对应 TS <c>runEndTask(task, input)</c>。
/// </summary>
public sealed record RunEndTaskRequest
{
    /// <summary>要创建的任务定义；必须是已安装的非内建任务。</summary>
    public required AnyDurableTask Task { get; init; }

    public object? Input { get; init; }
}

/// <summary>内建工具任务的钩子。对应 TS <c>ToolHooks</c>。</summary>
public interface IToolHooks
{
    /// <summary>intent 之前；首个 block 胜出，否则 arguments 替换调用参数。抛出即阻塞。</summary>
    Task<ToolHookDecision?> BeforeTool(ToolCallContent call, IHookApi api, Context context);

    /// <summary>执行之后、结果条目之前；替换结果。</summary>
    Task<ToolExecutionResult?> AfterTool(
        ToolCallContent call, ToolExecutionResult result, IHookApi api, Context context);
}

/// <summary>beforeTool 钩子的决策载荷。对应 TS <c>{ arguments?, block? }</c>。</summary>
public sealed record ToolHookDecision
{
    public IReadOnlyDictionary<string, object?>? Arguments { get; init; }

    public string? Block { get; init; }

    /// <summary>非 null：门闩停放，恢复后重新询问。对应 TS gate 的 park 结果。</summary>
    public ToolPark? Park { get; init; }
}

/// <summary>内建压缩任务的钩子。对应 TS <c>CompactionHooks</c>。</summary>
public interface ICompactionHooks
{
    /// <summary>
    /// 范围选择之后、摘要之前；首个决策胜出。entries 是摘要替换的活动条目（head 标记在前），
    /// messages 是其模型上下文（摘要器来源）；firstKept 是逐字保留的首个条目。
    /// </summary>
    Task<CompactionHookDecision?> BeforeCompact(CompactionInput compaction, IHookApi api, Context context);
}

/// <summary>beforeCompact 的输入。对应 TS 匿名形状。</summary>
public sealed record CompactionInput
{
    public required CompactionReason Reason { get; init; }

    public required IReadOnlyList<EntryRecord> Entries { get; init; }

    public required IReadOnlyList<ChatMessage> Messages { get; init; }

    public required EntryId FirstKept { get; init; }

    public string? Instructions { get; init; }
}

/// <summary>beforeCompact 的决策：拒绝或给出摘要。对应 TS <c>{ decline: true } | { summary }</c>。</summary>
public sealed record CompactionHookDecision
{
    public bool Decline { get; init; }

    public string? Summary { get; init; }
}
