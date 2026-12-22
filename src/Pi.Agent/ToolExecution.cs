using System.Diagnostics;
using System.Text.Json.Nodes;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Pi.Agent.Types;

namespace Pi.Agent;

/// <summary>
/// 工具批执行。对应 TS <c>executeToolCalls / executeToolCallsSequential /
/// executeToolCallsParallel / prepareToolCall / finalizeExecutedToolCall</c>。
/// <para>语义要点：预检（参数处理 + beforeToolCall）始终顺序执行；并行模式允许
/// 通过预检的工具并发执行——<c>tool_execution_end</c> 按完成序发出，而
/// tool-result 消息事件按助手消息中的源顺序发出；批提前终止仅在批内全部
/// 终结结果的 <c>Terminate</c> 均为 true 时生效。</para>
/// </summary>
public static partial class ToolExecution
{
    public sealed record ExecutedToolCallBatch(List<ToolResultMessage> Messages, bool Terminate);

    /// <summary>
    /// 按配置的模式分发执行。
    /// </summary>
    public static async Task<ExecutedToolCallBatch> ExecuteToolCalls(
        AgentContext context,
        AssistantMessage assistantMessage,
        AgentLoopConfig config,
        CancellationToken signal,
        AgentEventSink emit)
    {
        var toolCalls = assistantMessage.ToolCalls.ToList();
        var hasSequentialToolCall = toolCalls.Any(tc =>
            (context.Tools ?? []).Any(t => t.Name == tc.Name && t.ExecutionMode == ToolExecutionMode.Sequential));

        if (config.ToolExecution == ToolExecutionMode.Sequential || hasSequentialToolCall)
            return await ExecuteSequential(context, assistantMessage, toolCalls, config, signal, emit).ConfigureAwait(false);
        return await ExecuteParallel(context, assistantMessage, toolCalls, config, signal, emit).ConfigureAwait(false);
    }

    /// <summary>
    /// 单次工具调用走与模型发起调用完全相同的管线：参数准备、schema 准备、
    /// <c>beforeToolCall</c>、执行、<c>afterToolCall</c>。对应 TS <c>runToolCall</c>
    /// （agent-loop.ts）。不发事件、不加消息——供「工具再调工具」（ctx.executeTool）使用，
    /// 使钩子（如权限检查）对那些调用同样生效。
    /// <para>工具失败永不抛错：未知工具、参数错误、被阻断、执行抛异常都以
    /// <c>IsError = true</c> 返回。<paramref name="onUpdate"/> 的流式部分结果直接转发给调用方
    /// （TS 同款：runToolCall 不产生事件，onUpdate 由调用方决定去向）。</para>
    /// </summary>
    public static async Task<AgentToolCallOutcome> RunToolCallAsync(
        AgentContext context,
        AssistantMessage assistantMessage,
        ToolCallContent toolCall,
        AgentLoopConfig config,
        CancellationToken signal,
        AgentToolUpdateCallback? onUpdate = null)
    {
        var prepared = await PrepareToolCall(context, assistantMessage, toolCall, config, signal).ConfigureAwait(false);
        if (prepared is PreparedCall.Blocked blocked)
        {
            return new AgentToolCallOutcome(toolCall, blocked.Result, blocked.Result.IsError);
        }

        if (prepared is not PreparedCall.Ready ready)
        {
            throw new InvalidOperationException("Unknown prepared call");
        }

        var executed = await ExecutePreparedAsync(ready, signal, onUpdate).ConfigureAwait(false);
        return await Finalize(executed.Result, executed.DurationMs, ready, context, assistantMessage, config, signal)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// <see cref="ExecutePrepared"/> 的 onUpdate 直通变体：<see cref="RunToolCallAsync"/>
    /// 不经过事件槽，流式增量按 TS 的 <c>onUpdate</c> 回调转发。
    /// </summary>
    private static async Task<ExecutedToolResult> ExecutePreparedAsync(
        PreparedCall.Ready prepared,
        CancellationToken signal,
        AgentToolUpdateCallback? onUpdate)
    {
        var startedAt = Stopwatch.GetTimestamp();
        long Elapsed() => (long)Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);

        try
        {
            var result = await prepared.Tool.Execute(
                prepared.ToolCall.Id, prepared.Args, signal, onUpdate).ConfigureAwait(false);
            return new ExecutedToolResult(result, Elapsed());
        }
        catch (OperationCanceledException)
        {
            // 中止沿取消路径传播（由上层运行决定退出方式）。
            throw;
        }
        catch (Exception error)
        {
            // 抛出的错误视为失败结果（模型可见文本，UI 可读异常）。
            return new ExecutedToolResult(AgentToolResult.FromError(error.Message), Elapsed());
        }
    }

    /// <summary>
    /// 输出被 token 上限截断的助手消息中的全部工具调用一律报错：
    /// 流式参数经 JSON 抢救解析后可能"看似完整实则截断"，不可执行。
    /// 对应 TS <c>failToolCallsFromTruncatedMessage</c>。
    /// </summary>
    public static async Task<ExecutedToolCallBatch> FailToolCallsFromTruncatedMessage(
        IReadOnlyList<ToolCallContent> toolCalls, AgentEventSink emit)
    {
        var messages = new List<ToolResultMessage>();
        foreach (var toolCall in toolCalls)
        {
            await emit(new AgentEvent.ToolExecutionStart(toolCall.Id, toolCall.Name, toolCall.Arguments)).ConfigureAwait(false);
            var outcome = new AgentToolCallOutcome(toolCall, AgentToolResult.FromError(
                $"Tool call \"{toolCall.Name}\" was not executed: the response hit the output token limit, "
                + "so its arguments may be truncated. Re-issue the tool call with complete arguments."), true);
            await emit(new AgentEvent.ToolExecutionEnd(toolCall.Id, toolCall.Name, outcome.Result, true)).ConfigureAwait(false);
            var message = CreateToolResultMessage(outcome);
            await emit(new AgentEvent.MessageStart(message)).ConfigureAwait(false);
            await emit(new AgentEvent.MessageEnd(message)).ConfigureAwait(false);
            messages.Add(message);
        }
        return new ExecutedToolCallBatch(messages, Terminate: false);
    }

    // ---------- 顺序执行 ----------

    private static async Task<ExecutedToolCallBatch> ExecuteSequential(
        AgentContext context,
        AssistantMessage assistantMessage,
        IReadOnlyList<ToolCallContent> toolCalls,
        AgentLoopConfig config,
        CancellationToken signal,
        AgentEventSink emit)
    {
        var messages = new List<ToolResultMessage>();
        var finalized = new List<AgentToolCallOutcome>();
        foreach (var toolCall in toolCalls)
        {
            var outcome = await ExecuteOne(context, assistantMessage, toolCall, config, signal, emit).ConfigureAwait(false);
            finalized.Add(outcome);
            // 顺序模式：每个调用终结后立即发出 end 事件。
            await emit(new AgentEvent.ToolExecutionEnd(
                outcome.ToolCall.Id, outcome.ToolCall.Name, outcome.Result, outcome.IsError, outcome.DurationMs))
                .ConfigureAwait(false);
            var message = CreateToolResultMessage(outcome);
            await emit(new AgentEvent.MessageStart(message)).ConfigureAwait(false);
            await emit(new AgentEvent.MessageEnd(message)).ConfigureAwait(false);
            messages.Add(message);
        }
        return new ExecutedToolCallBatch(messages, ShouldTerminateBatch(finalized));
    }

    /// <summary>顺序执行单个调用：预检 → 执行 → 终结（start 事件在预检前发出）。</summary>
    private static async Task<AgentToolCallOutcome> ExecuteOne(
        AgentContext context,
        AssistantMessage assistantMessage,
        ToolCallContent toolCall,
        AgentLoopConfig config,
        CancellationToken signal,
        AgentEventSink emit)
    {
        await emit(new AgentEvent.ToolExecutionStart(toolCall.Id, toolCall.Name, toolCall.Arguments)).ConfigureAwait(false);
        var prepared = await PrepareToolCall(context, assistantMessage, toolCall, config, signal).ConfigureAwait(false);
        return prepared switch
        {
            PreparedCall.Blocked blocked => new AgentToolCallOutcome(toolCall, blocked.Result, blocked.Result.IsError),
            PreparedCall.Ready ready => await ExecuteAndFinalize(ready, context, assistantMessage, config, signal, emit).ConfigureAwait(false),
            _ => throw new InvalidOperationException("Unknown prepared call"),
        };
    }

    // ---------- 并行执行 ----------

    private static async Task<ExecutedToolCallBatch> ExecuteParallel(
        AgentContext context,
        AssistantMessage assistantMessage,
        IReadOnlyList<ToolCallContent> toolCalls,
        AgentLoopConfig config,
        CancellationToken signal,
        AgentEventSink emit)
    {
        // 阶段一：顺序预检（发出 start 事件；参数处理 + beforeToolCall 阻断）。
        var prepared = new List<PreparedCall>(toolCalls.Count);
        foreach (var toolCall in toolCalls)
        {
            await emit(new AgentEvent.ToolExecutionStart(toolCall.Id, toolCall.Name, toolCall.Arguments)).ConfigureAwait(false);
            prepared.Add(await PrepareToolCall(context, assistantMessage, toolCall, config, signal).ConfigureAwait(false));
        }

        // 阶段二：并行执行通过预检的调用（blocked 结果直接作为产出）。
        var tasks = new List<Task<(int Index, AgentToolCallOutcome Outcome)>>();
        for (var index = 0; index < prepared.Count; index++)
        {
            var currentIndex = index;
            var current = prepared[index];
            tasks.Add(Task.Run(async () =>
            {
                var outcome = current switch
                {
                    PreparedCall.Blocked blocked => new AgentToolCallOutcome(
                        blocked.ToolCall, blocked.Result, blocked.Result.IsError),
                    PreparedCall.Ready ready => await ExecuteAndFinalize(
                        ready, context, assistantMessage, config, signal, emit).ConfigureAwait(false),
                    _ => throw new InvalidOperationException("Unknown prepared call"),
                };
                return (currentIndex, outcome);
            }, CancellationToken.None));
        }

        var completed = new Dictionary<int, AgentToolCallOutcome>();
#if NET8_0
        // Task.WhenEach 是 .NET 9 新增 API；net8.0 用下面的 WhenAny 循环保持完成序语义。
        await foreach (var finished in WhenEachNet8(tasks).ConfigureAwait(false))
#else
        await foreach (var finished in Task.WhenEach(tasks).ConfigureAwait(false))
#endif
        {
            var (index, outcome) = finished.Result;
            completed[index] = outcome;
            // end 事件按完成序发出（对齐 TS 的完成顺序语义）。
            await emit(new AgentEvent.ToolExecutionEnd(
                outcome.ToolCall.Id, outcome.ToolCall.Name, outcome.Result, outcome.IsError, outcome.DurationMs))
                .ConfigureAwait(false);
        }

        // 阶段三：tool-result 消息按助手消息源顺序合成并发出。
        var messages = new List<ToolResultMessage>();
        var finalized = new List<AgentToolCallOutcome>();
        for (var index = 0; index < toolCalls.Count; index++)
        {
            var outcome = completed[index];
            finalized.Add(outcome);
            var message = CreateToolResultMessage(outcome);
            await emit(new AgentEvent.MessageStart(message)).ConfigureAwait(false);
            await emit(new AgentEvent.MessageEnd(message)).ConfigureAwait(false);
            messages.Add(message);
        }
        return new ExecutedToolCallBatch(messages, ShouldTerminateBatch(finalized));
    }

    // ---------- 预检结果 ----------

    /// <summary>预检结果的判别联合：可执行 / 被阻断。</summary>
    private abstract record PreparedCall
    {
        private PreparedCall() { }

        public sealed record Ready(ToolCallContent ToolCall, AgentTool Tool, object? Args) : PreparedCall;

        public sealed record Blocked(ToolCallContent ToolCall, AgentToolResult Result, bool Terminate) : PreparedCall;
    }

    /// <summary>
    /// 预检：查找工具 → prepareArguments 垫片 → Schema 校验 → beforeToolCall（可阻断）。
    /// 找不到工具 / 参数处理失败 / 校验失败 / 阻断决策都会产出错误结果（跳过执行）。
    /// </summary>
    private static async Task<PreparedCall> PrepareToolCall(
        AgentContext context,
        AssistantMessage assistantMessage,
        ToolCallContent toolCall,
        AgentLoopConfig config,
        CancellationToken signal)
    {
        // 批次中途 abort 后，剩余的调用不再预检、也不询问 beforeToolCall；调用方仍会为每个
        // 调用记录一条 "Operation aborted" 错误结果，避免会话里留下没有结果的工具调用（#9986）。
        if (signal.IsCancellationRequested)
            return new PreparedCall.Blocked(toolCall, AgentToolResult.FromError("Operation aborted"), false);

        var tool = (context.Tools ?? []).FirstOrDefault(t => t.Name == toolCall.Name);
        if (tool is null)
        {
            // 上游 1.11.0：应用可用 missingToolError 自定义缺失工具的错误文本（例如指出
            // 该工具只在 codemode 脚本中可用）。返回 null 时回退到默认文本。
            var message = config.MissingToolError?.Invoke(toolCall) ?? $"Tool not found: {toolCall.Name}";
            return new PreparedCall.Blocked(toolCall, AgentToolResult.FromError(message), false);
        }

        // 参数兼容垫片。
        object? preparedArgs = toolCall.Arguments;
        try
        {
            if (tool.PrepareArguments is not null)
                preparedArgs = tool.PrepareArguments(preparedArgs);
        }
        catch (Exception error)
        {
            return new PreparedCall.Blocked(
                toolCall,
                AgentToolResult.FromError($"Invalid arguments for tool {toolCall.Name}: {error.Message}"),
                false);
        }

        // Schema 校验（上游 validateToolArguments）。校验在 beforeToolCall 之前，
        // 失败即以 isError 结果回给模型；「模型给的参数文本不是合法 JSON」由
        // argumentsError 短路，绝不让工具带着残缺字段执行（上游 #10897）。
        // 工具拿到的是强制类型转换后的参数，与 TS 的 validatedArgs 一致。
        // TS 的 ToolCall.arguments 恒为对象（解析失败也是 {}），C# 侧手工构造/Faux 可能给
        // null，先归一再校验，避免「对象 schema + null」被误判成校验失败。
        preparedArgs ??= new JsonObject();
        object? args;
        try
        {
            args = Validation.ValidateToolArguments(tool.Definition, toolCall with { Arguments = preparedArgs });
        }
        catch (InvalidOperationException error)
        {
            return new PreparedCall.Blocked(toolCall, AgentToolResult.FromError(error.Message), false);
        }

        if (config.BeforeToolCall is not null)
        {
            var decision = await config.BeforeToolCall(
                new BeforeToolCallContext(assistantMessage, toolCall, args, context), signal).ConfigureAwait(false);
            if (decision?.Block == true)
            {
                var reason = decision.Reason ?? $"Tool call \"{toolCall.Name}\" was blocked.";
                return new PreparedCall.Blocked(
                    toolCall, AgentToolResult.FromError(reason), decision.Terminate == true);
            }
        }

        return new PreparedCall.Ready(toolCall, tool, args);
    }

    // ---------- 执行 / 终结 ----------

    private static async Task<AgentToolCallOutcome> ExecuteAndFinalize(
        PreparedCall.Ready prepared,
        AgentContext context,
        AssistantMessage assistantMessage,
        AgentLoopConfig config,
        CancellationToken signal,
        AgentEventSink emit)
    {
        var executed = await ExecutePrepared(prepared, signal, emit).ConfigureAwait(false);
        return await Finalize(executed.Result, executed.DurationMs, prepared, context, assistantMessage, config, signal)
            .ConfigureAwait(false);
    }

    /// <summary>执行结果 + 单调时钟测得的耗时（毫秒）。对应 TS <c>ExecutedToolCallOutcome</c>。</summary>
    private sealed record ExecutedToolResult(AgentToolResult Result, long DurationMs);

    /// <summary>执行已预检的工具调用（onUpdate 转发为 tool_execution_update 事件）。</summary>
    private static async Task<ExecutedToolResult> ExecutePrepared(
        PreparedCall.Ready prepared,
        CancellationToken signal,
        AgentEventSink emit)
    {
        var startedAt = Stopwatch.GetTimestamp();
        long Elapsed() => (long)Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);

        try
        {
            // onUpdate 转发为 tool_execution_update 事件（对齐 TS 的 emitToolExecutionUpdate）。
            AgentToolUpdateCallback? onUpdate = partial =>
                emit(new AgentEvent.ToolExecutionUpdate(
                    prepared.ToolCall.Id, prepared.ToolCall.Name, prepared.Args, partial));
            var result = await prepared.Tool.Execute(prepared.ToolCall.Id, prepared.Args, signal, onUpdate).ConfigureAwait(false);
            return new ExecutedToolResult(result, Elapsed());
        }
        catch (OperationCanceledException)
        {
            // 中止沿取消路径传播（由上层运行决定退出方式）。
            throw;
        }
        catch (Exception error)
        {
            // 抛出的错误视为失败结果（模型可见文本，UI 可读异常）。
            return new ExecutedToolResult(AgentToolResult.FromError(error.Message), Elapsed());
        }
    }

    /// <summary>应用 afterToolCall 覆盖并产出最终结果。对应 TS <c>finalizeExecutedToolCall</c>。</summary>
    private static async Task<AgentToolCallOutcome> Finalize(
        AgentToolResult executed,
        long durationMs,
        PreparedCall.Ready prepared,
        AgentContext context,
        AssistantMessage assistantMessage,
        AgentLoopConfig config,
        CancellationToken signal)
    {
        var result = executed;
        var isError = executed.IsError;

        if (config.AfterToolCall is not null)
        {
            var patch = await config.AfterToolCall(
                new AfterToolCallContext(assistantMessage, prepared.ToolCall, prepared.Args, executed, isError, context),
                signal).ConfigureAwait(false);
            if (patch is not null)
            {
                // 逐字段覆盖：提供即替换，省略即保留原值；无深合并。
                result = executed with
                {
                    Content = patch.Content ?? executed.Content,
                    Details = patch.Details ?? executed.Details,
                    UsageStats = patch.UsageStats ?? executed.UsageStats,
                    IsError = patch.IsError ?? isError,
                    Terminate = patch.Terminate ?? executed.Terminate,
                };
                if (patch.StructuredContent is not null)
                    result = result with { StructuredContent = patch.StructuredContent };
                // content 被替换而未提供 structuredContent 时，结构化内容失效（可能不再匹配）。
                else if (patch.Content is not null)
                    result = result with { StructuredContent = null };
                isError = result.IsError;
            }
        }

        return new AgentToolCallOutcome(prepared.ToolCall, result, isError) { DurationMs = durationMs };
    }

    /// <summary>批提前终止：所有终结结果均要求终止才生效。</summary>
    private static bool ShouldTerminateBatch(IReadOnlyList<AgentToolCallOutcome> finalized)
        => finalized.Count > 0 && finalized.All(o => o.Result.Terminate);

    /// <summary>把工具结果合成为 toolResult 消息（源顺序）。</summary>
    private static ToolResultMessage CreateToolResultMessage(AgentToolCallOutcome outcome)
        => new(
            outcome.ToolCall.Id,
            outcome.ToolCall.Name,
            outcome.Result.Content,
            outcome.IsError,
            outcome.Result.Details,
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            DurationMs = outcome.DurationMs,
        };
#if NET8_0
    /// <summary>net8.0 stand-in for <c>Task.WhenEach</c> (.NET 9): yield tasks in completion order.</summary>
    private static async IAsyncEnumerable<Task<T>> WhenEachNet8<T>(IEnumerable<Task<T>> tasks)
    {
        var remaining = new List<Task<T>>(tasks);
        while (remaining.Count > 0)
        {
            var finished = await Task.WhenAny(remaining).ConfigureAwait(false);
            remaining.Remove(finished);
            yield return finished;
        }
    }
#endif
}
