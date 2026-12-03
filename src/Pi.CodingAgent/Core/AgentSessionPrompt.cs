using Pi.Agent.Types;
using Pi.Ai.Models;
using Pi.Ai.Types;
using Pi.Ai.Utils;
using Pi.CodingAgent.Core.Extensions;
using Pi.CodingAgent.Utils;
using Pi.CodingAgent.Utils.Image;
using PromptTemplatesApi = Pi.CodingAgent.Core.PromptTemplates;
using SystemPromptApi = Pi.CodingAgent.Core.SystemPrompt;

namespace Pi.CodingAgent.Core;

// ============================================================================
// AgentSession 的提示词编排 — TS `agent-session.ts` 的 `prompt`（1954-2097）、
// `_runAgentPrompt`（1808-1837）、`_handlePostAgentRun`（1839-1877）、
// `_runBeforeSettleBoundary`（1879-1910）、`_tryExecuteExtensionCommand`（2103-2130）、
// `_emitSessionCompactFailed`（1041-1045）、`_omitRecoveryAttempt`（1224-1241）、
// `_prepareRetry`（3697-3740）、`_finishCancelledRetry`（3743-3753）、`_recordSelection`（612-626）。
// ============================================================================
//
// 9a～9e 已把循环控制流、输入归一化、边界判定与重试/压缩门抽成静态叶子
// （AgentSessionLoop / AgentSessionCompaction）；本文件是**实例接线层**：
// 把叶子按 TS 的分支顺序串起来，读写实例状态（`_agentRunAbortRequested` /
// `_retryAttempt` / `_failedResponse` / `_runSystemPromptOptions` / 四个 abort controller）。

public partial class AgentSession
{
    // =========================================================================
    // prompt（TS 1954-2097）
    // =========================================================================

    /// <summary>
    /// 提交一条提示词。TS <c>prompt(text, options?)</c>。
    /// </summary>
    /// <remarks>
    /// 分支顺序即 TS 的求值顺序：settled 延迟 → 扩展命令 → 压缩中拒绝 → input 处理器 →
    /// 模板展开 → 流式排队 → 冲刷待发消息 → 模型/凭据校验 → 提交前压缩检查 →
    /// before_agent_start → 图片归一 → 消息装配 → 运行。
    /// </remarks>
    public async Task PromptAsync(string text, PromptOptions? options = null)
    {
        // agent_settled 事件派发中提交的提示词延后到派发结束，避免重入 run 生命周期。
        if (_isEmittingAgentSettled)
        {
            _deferredSettledActions.Add(() => PromptAsync(text, options));
            return;
        }

        var expandPromptTemplates = options?.ExpandPromptTemplates ?? true;
        var preflightResult = options?.PreflightResult;

        // 扩展命令优先（流式中也可执行）：命令自己经 pi.sendMessage() 管 LLM 交互。
        if (ShouldTryExecuteExtensionCommand(expandPromptTemplates, text))
        {
            if (await TryExecuteExtensionCommandAsync(text).ConfigureAwait(false))
            {
                preflightResult?.Invoke(PromptDisposition.Handled);
                return;
            }
        }

        // 上游 1.5.1 #9155：压缩或分支摘要进行中拒绝提交提示词（原先只查 manual compaction）。
        if (_compactionAbortController is not null || _branchSummaryAbortController is not null)
        {
            throw new InvalidOperationException(
                "Cannot submit a prompt while compaction is in progress. Wait for compaction to finish and retry.");
        }

        // 上游 1.5.1 #9155：异步预检（input 处理器 / 鉴权）期间占位，避免树导航与之重叠。
        // StartRunAsync 会同步把 run 标记为 active，故预检结束与 run 开始之间没有空隙。
        _promptPreflightCount++;
        (string Text, IReadOnlyList<ImageContent>? Images)? prepared;
        try
        {
            prepared = await PreparePromptAsync(text, options, expandPromptTemplates, preflightResult)
                .ConfigureAwait(false);
            if (prepared is null) return;
            // 流式期间发来的提示词排队进当前运行，不要求模型与凭据。
            if (IsStreaming)
            {
                await QueuePromptAsync(prepared.Value.Text, prepared.Value.Images, options).ConfigureAwait(false);
                return;
            }
            await ValidateModelAndAuthAsync().ConfigureAwait(false);
        }
        finally
        {
            _promptPreflightCount--;
        }

        // 再查一次：上面的 await 会让出，同一 tick 里另一条 prompt 可能已经启动运行（上游 #12186）。
        // 启动第二次运行会在 before_agent_start 之后于 agent.prompt() 失败，且 nextTurn 消息已被消费。
        // 这里与 StartRunAsync 标记运行为 active 之间没有 await，所以只有一条 prompt 能启动。
        if (IsStreaming)
        {
            await QueuePromptAsync(prepared.Value.Text, prepared.Value.Images, options).ConfigureAwait(false);
            return;
        }

        await StartRunAsync(
            new ExtensionEvent.BeforeAgentStartTrigger.User(prepared.Value.Text, prepared.Value.Images),
            () => preflightResult?.Invoke(PromptDisposition.Started)).ConfigureAwait(false);
    }

    /// <summary>按 <c>streamingBehavior</c> 把展开后的提示词排进当前运行；没有该选项时抛错。</summary>
    private async Task QueuePromptAsync(
        string text, IReadOnlyList<ImageContent>? images, PromptOptions? options)
    {
        if (options?.StreamingBehavior is null)
        {
            throw new InvalidOperationException(
                "Agent is already processing. Specify streamingBehavior ('steer' or 'followUp') to queue the message.");
        }
        if (options.StreamingBehavior == "followUp")
        {
            await QueueFollowUpAsync(text, images).ConfigureAwait(false);
        }
        else
        {
            await QueueSteerAsync(text, images).ConfigureAwait(false);
        }
        options.PreflightResult?.Invoke(PromptDisposition.Queued);
    }

    /// <summary>没有选中模型或其 provider 没有可用凭据时抛错。</summary>
    private async Task ValidateModelAndAuthAsync()
    {
        var model = Model;
        if (model is null)
        {
            throw new InvalidOperationException(AuthGuidance.FormatNoModelSelectedMessage());
        }
        var hasConfiguredAuth = _modelRuntime.HasConfiguredAuth(model.Provider)
            || await _modelRuntime.CheckAuthAsync(model.Provider).ConfigureAwait(false) is not null;
        if (hasConfiguredAuth) return;
        if (_modelRuntime.IsUsingOAuth(model.Provider))
        {
            throw new InvalidOperationException(
                $"Authentication failed for \"{model.Provider}\". "
                + "Credentials may have expired or network is unavailable. "
                + $"Run '/login {model.Provider}' to re-authenticate.");
        }
        throw new InvalidOperationException(AuthGuidance.FormatNoApiKeyFoundMessage(model.Provider));
    }

    /// <summary>
    /// 上游 1.5.1 #9155 的 <c>_preparePrompt</c>：input 事件 → skill/模板展开 → 流式中排队 →
    /// 模型/鉴权校验，返回 run 触发器；被处理或排队时返回 <c>null</c>（并上报处置）。
    /// </summary>
    private async Task<(string Text, IReadOnlyList<ImageContent>? Images)?> PreparePromptAsync(
        string text,
        PromptOptions? options,
        bool expandPromptTemplates,
        Action<string>? preflightResult)
    {
        // input 事件在 skill/模板展开**之前**派发，供扩展拦截。
        var processedInput = await RunInputHandlersAsync(
            text,
            options?.Images,
            options?.Source ?? InputSource.Interactive,
            IsStreaming ? options?.StreamingBehavior : null).ConfigureAwait(false);
        if (processedInput is null)
        {
            preflightResult?.Invoke(PromptDisposition.Handled);
            return null;
        }

        var currentText = processedInput.Text;
        var currentImages = processedInput.Images;

        var expandedText = currentText;
        if (expandPromptTemplates)
        {
            expandedText = ExpandSkillCommandForSession(expandedText);
            expandedText = PromptTemplatesApi.ExpandPromptTemplate(expandedText, [.. PromptTemplates]);
        }

        return (expandedText, currentImages);
    }

    /// <summary>
    /// 从用户消息或自定义消息启动一轮。会话从此刻起就算忙：<c>before_agent_start</c> 处理器运行期间
    /// 发来的消息进入本轮的待发队列，而不是另起一轮；期间请求的中止会在运行真正开始后立刻生效。
    /// TS <c>_startRun(trigger, onStarted)</c>。
    /// </summary>
    /// <param name="trigger">启动本轮的消息。</param>
    /// <param name="onStarted">消息准备好之后、第一次请求之前调用一次。</param>
    public async Task StartRunAsync(ExtensionEvent.BeforeAgentStartTrigger trigger, Action? onStarted = null)
    {
        _isAgentRunActive = true;
        _agentRunAbortRequested = false;
        ChatMessage[] messages;
        try
        {
            messages = await PrepareRunAsync(trigger).ConfigureAwait(false);
        }
        catch
        {
            _isAgentRunActive = false;
            FlushPendingBashMessages();
            FlushPendingCustomMessages();
            ResolveIdleWaitIfIdle();
            throw;
        }

        // 启动期间攒下的消息排在本轮起始消息之前，与它们在空闲时到达的效果一致。此时还没有运行，
        // 所以不会把一次工具调用和它的结果拆开。
        FlushPendingBashMessages();
        FlushPendingCustomMessages();
        onStarted?.Invoke();

        // 提交前的压缩可能排定了重试；新提示词取代它。
        _failedResponse = null;
        RecordSelection();
        // 本轮运行会把装载写进 transcript；到此刻仍未注册的恢复工具被丢弃。
        _pendingToolNames.Clear();
        await RunLoopAsync(messages).ConfigureAwait(false);
    }

    /// <summary>
    /// 准备一轮运行，返回它的起始消息：必要时先压缩，派发 <c>before_agent_start</c>，应用本轮的提示词
    /// 选项与工具装载，再装配起始消息 + 待发的 nextTurn 消息（此处消费）+ 处理器消息；提示词有变时
    /// 前面再加一条 system patch。TS <c>_prepareRun(trigger)</c>。
    /// </summary>
    private async Task<ChatMessage[]> PrepareRunAsync(ExtensionEvent.BeforeAgentStartTrigger trigger)
    {
        // 提交前的压缩检查（接住被中止的响应）。用户的新提示词在下面发送，故此处**不**调 agent.continue()。
        var lastAssistant = FindLastAssistantMessage(_agent.Messages);
        if (lastAssistant is not null)
        {
            await CheckCompactionAsync(lastAssistant, skipAbortedCheck: false).ConfigureAwait(false);
        }

        // before_agent_start 在图片归一**之前**派发：扩展驱动的模型选择决定缩放档位。
        var selectedToolsBefore = _baseSystemPromptOptions.SelectedTools;
        var result = await _extensionRunner.EmitBeforeAgentStartAsync(
            trigger,
            SystemPromptApi.ToBuildSystemPromptOptions(_baseSystemPromptOptions)).ConfigureAwait(false);

        // 处理器可能改 event.systemPromptOptions.selectedTools，也可能调 setActiveTools()（改的是活的装载）。
        // 显式编辑优先；否则以活的装载为准，故 setActiveTools() 的结果不会被这里覆盖回去。
        var resultOptions = result.SystemPromptOptions;
        var handlerEditedTools = resultOptions.SelectedTools.Count != selectedToolsBefore.Count
            || resultOptions.SelectedTools.Where((name, index) => name != selectedToolsBefore[index]).Any();
        if (!handlerEditedTools)
        {
            resultOptions = resultOptions with { SelectedTools = GetActiveToolNames() };
        }

        // 消息在钩子与图片归一**之后**才装配。
        var messages = new List<ChatMessage>();
        if (trigger is ExtensionEvent.BeforeAgentStartTrigger.Custom custom)
        {
            messages.Add(custom.Message);
        }
        else
        {
            var user = (ExtensionEvent.BeforeAgentStartTrigger.User)trigger;
            // 图片在 before_agent_start 之后归一：扩展驱动的模型选择决定档位。
            var normalized = await NormalizePromptImagesAsync(user.Images, ProcessPromptImageAsync).ConfigureAwait(false);
            var userText = normalized.Hints.Count > 0
                ? $"{user.Prompt}\n\n{string.Join("\n", normalized.Hints)}"
                : user.Prompt;

            var userContent = new List<ContentBlock> { new TextContent(userText) };
            userContent.AddRange(normalized.Images);
            messages.Add(new UserMessage(userContent, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        }

        // 待发的 "nextTurn" 消息随起始消息一起注入为上下文。
        messages.AddRange(_pendingNextTurnMessages);
        _pendingNextTurnMessages.Clear();

        foreach (var customMessage in result.Messages)
        {
            messages.Add(new CustomMessage(
                customMessage.CustomType,
                customMessage.Content,
                customMessage.Display,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            {
                Details = customMessage.Details,
            });
        }

        var (appliedOptions, updateMessage) = PreparePromptAndToolLoadout(resultOptions, messages);
        _runSystemPromptOptions = appliedOptions;
        if (updateMessage is not null)
        {
            messages.Insert(0, updateMessage);
        }

        return [.. messages];
    }

    /// <summary>TS <c>_normalizePromptImages</c> 里 <c>processImage(...)</c> 的入参准备（差异 C94）。</summary>
    private Task<ProcessImageResult> ProcessPromptImageAsync(ImageContent image)
    {
        var resizeProfile = LimitsModel()?.InputLimits?.Images?.Resize;
        return ImageProcess.ProcessImageAsync(
            LenientBase64.Decode(image.Data),
            image.MimeType ?? string.Empty,
            new ProcessImageOptions
            {
                AutoResizeImages = SettingsManager.GetImageAutoResize(),
                ResizeOptions = resizeProfile is null ? null : ImageResizeOptions.FromModelProfile(resizeProfile),
            });
    }

    // =========================================================================
    // 运行循环（TS 1808-1910）
    // =========================================================================

    /// <summary>
    /// 直接以给定消息跑一轮，跳过准备阶段（不压缩、不派发 <c>before_agent_start</c>）。
    /// 常规入口是 <see cref="StartRunAsync"/>；这条留给已经准备好消息的调用方。
    /// TS 合并前 <c>_runAgentPrompt(messages)</c> 的语义。
    /// </summary>
    public Task RunAgentPromptAsync(params ChatMessage[] messages)
    {
        _agentRunAbortRequested = false;
        _failedResponse = null;
        RecordSelection();
        _pendingToolNames.Clear();
        _isAgentRunActive = true;
        return RunLoopAsync(messages);
    }

    /// <summary>本轮的模型请求与后处理循环，直到停止条件成立。TS <c>_runAgentPrompt</c> 的循环体。</summary>
    private async Task RunLoopAsync(ChatMessage[] messages)
    {
        try
        {
            await _agent.Prompt(messages).ConfigureAwait(false);
            while (!_agentRunAbortRequested)
            {
                var postRun = await HandlePostAgentRunAsync().ConfigureAwait(false);
                var abortAfterPostRun = _agentRunAbortRequested;

                var beforeSettle = false;
                var abortAfterBeforeSettle = abortAfterPostRun;
                if (!postRun && !abortAfterPostRun)
                {
                    // TS 的 `||` 短路：已请求中止时不调用 _runBeforeSettleBoundary()。
                    beforeSettle = await RunBeforeSettleBoundaryAsync().ConfigureAwait(false);
                    abortAfterBeforeSettle = _agentRunAbortRequested;
                }

                var action = ResolvePromptLoopStep(new PromptLoopIteration
                {
                    AbortRequestedAtStart = false,
                    PostAgentRunContinued = postRun,
                    AbortRequestedAfterPostRun = abortAfterPostRun,
                    BeforeSettleContinued = beforeSettle,
                    AbortRequestedAfterBeforeSettle = abortAfterBeforeSettle,
                });

                if (action == PromptLoopAction.Stop)
                {
                    break;
                }

                await _agent.Continue().ConfigureAwait(false);
            }
        }
        finally
        {
            if (_agentRunAbortRequested)
            {
                FinishCancelledRetry();
            }

            _failedResponse = null;
            _runSystemPromptOptions = null;
            FlushPendingBashMessages();
            FlushPendingCustomMessages();
            await EmitAgentSettledAsync().ConfigureAwait(false);
        }
    }

    /// <summary>TS <c>_handlePostAgentRun()</c>（TS 1839-1877）。</summary>
    private async Task<bool> HandlePostAgentRunAsync()
    {
        var message = _lastAssistantMessage;
        _lastAssistantMessage = null;

        if (_agentRunAbortRequested)
        {
            FinishCancelledRetry();
            return false;
        }

        if (message is null)
        {
            return _agent.HasQueuedMessages();
        }

        if (IsRetryableError(message, ContextWindowForMessage(message))
            && await PrepareRetryAsync(message).ConfigureAwait(false))
        {
            if (_agentRunAbortRequested)
            {
                FinishCancelledRetry();
            }

            _failedResponse = message;
            return !_agentRunAbortRequested;
        }

        if (_agentRunAbortRequested)
        {
            FinishCancelledRetry();
            return false;
        }

        if (message.StopReason == StopReason.Error && _retryAttempt > 0)
        {
            Emit(new AgentSessionEvent.AutoRetryEndEvent(
                Success: false,
                Attempt: _retryAttempt,
                FinalError: message.ErrorMessage));
            _retryAttempt = 0;
        }

        if (await CheckCompactionAsync(message, skipAbortedCheck: true).ConfigureAwait(false))
        {
            return !_agentRunAbortRequested;
        }

        // 低层循环在 agent_end 之前排空两个队列。agent_end 处理器排队的消息需要一次新的 run，
        // 才会让 pre-settlement 处理器触发。
        return !_agentRunAbortRequested && _agent.HasQueuedMessages();
    }

    /// <summary>TS <c>_runBeforeSettleBoundary()</c>（TS 1879-1910）。</summary>
    private async Task<bool> RunBeforeSettleBoundaryAsync()
    {
        if (!_extensionRunner.HasHandlers(ExtensionEventNames.AgentBeforeSettle))
        {
            return _agent.HasQueuedMessages();
        }

        _isBeforeSettle = true;
        _abortDuringBeforeSettle = false;
        try
        {
            var result = await _extensionRunner.EmitBoundaryAsync(
                new ExtensionEvent.AgentBeforeSettle { Outcome = _lastActivityOutcome },
                drafts => Task.FromResult(BuildBoundaryContext(drafts, SessionBoundaryKind.AgentBeforeSettle)))
                .ConfigureAwait(false);

            CommitBoundaryDrafts(result.Entries);
            FlushPendingCustomMessages();
            var finalContext = BuildBoundaryContext([], SessionBoundaryKind.AgentBeforeSettle);
            if (_abortDuringBeforeSettle)
            {
                return false;
            }

            var shouldContinue = result.Continue || _agent.HasQueuedMessages();
            if (shouldContinue && !finalContext.CanContinue)
            {
                if (result.Continue)
                {
                    ReportInvalidBoundaryContinuation(SessionBoundaryKind.AgentBeforeSettle);
                }

                return false;
            }

            return shouldContinue;
        }
        finally
        {
            _isBeforeSettle = false;
        }
    }

    /// <summary>TS <c>_tryExecuteExtensionCommand(text)</c>（TS 2103-2130）：命中并执行返回 <c>true</c>。</summary>
    private async Task<bool> TryExecuteExtensionCommandAsync(string text)
    {
        var spaceIndex = text.IndexOf(' ');
        var commandName = spaceIndex == -1 ? text[1..] : text[1..spaceIndex];
        var args = spaceIndex == -1 ? string.Empty : text[(spaceIndex + 1)..];

        var command = _extensionRunner.GetCommand(commandName);
        if (command is null)
        {
            return false;
        }

        var ctx = _extensionRunner.CreateCommandContext();
        try
        {
            await command.Handler(args, ctx).ConfigureAwait(false);
            return true;
        }
        catch (Exception error)
        {
            _extensionRunner.EmitError(new ExtensionError(
                $"command:{commandName}",
                "command",
                error.Message,
                error.StackTrace));
            return true;
        }
    }

    // =========================================================================
    // 重试（TS 3697-3753）
    // =========================================================================

    /// <summary>TS <c>_prepareRetry(message)</c>（TS 3697-3740）：排定一次退避重试。</summary>
    private async Task<bool> PrepareRetryAsync(AssistantMessage message)
    {
        var settings = SettingsManager.GetRetrySettings();
        var (shouldRetry, nextAttempt) = AdvanceRetryAttempt(settings.Enabled, _retryAttempt, settings.MaxRetries);
        _retryAttempt = nextAttempt;
        if (!shouldRetry)
        {
            return false;
        }

        var policy = new RetryPolicy
        {
            Enabled = settings.Enabled,
            MaxRetries = settings.MaxRetries,
            BaseDelayMs = settings.BaseDelayMs,
            MaxAgentDelayMs = settings.MaxAgentDelayMs,
        };
        var delayMs = Retry.RetryDelayMs(policy, _retryAttempt);

        Emit(new AgentSessionEvent.AutoRetryStartEvent(
            Attempt: _retryAttempt,
            MaxAttempts: settings.MaxRetries,
            DelayMs: (int)delayMs,
            ErrorMessage: ResolveRetryErrorMessage(message.ErrorMessage)));

        // 失败的一次保留在原始历史里，但以 context_edit 从模型投影里剔除。
        OmitRecoveryAttempt(message);

        _retryAbortController = new CancellationTokenSource();
        try
        {
            await Pi.CodingAgent.Utils.Sleep.SleepAsync((int)delayMs, _retryAbortController.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 退避期间被中止——发出结束事件让 UI 清理。
            FinishCancelledRetry();
            return false;
        }
        finally
        {
            _retryAbortController = null;
        }

        return true;
    }

    /// <summary>TS <c>_finishCancelledRetry()</c>（TS 3743-3753）。</summary>
    private void FinishCancelledRetry()
    {
        if (!ShouldEmitCancelledRetry(_retryAttempt))
        {
            return;
        }

        var attempt = _retryAttempt;
        _retryAttempt = 0;
        Emit(new AgentSessionEvent.AutoRetryEndEvent(
            Success: false,
            Attempt: attempt,
            FinalError: "Retry cancelled"));
    }

    /// <summary>
    /// TS <c>_omitRecoveryAttempt(message)</c>（TS 1236-1262）：把失败的一次尝试连同应答它的工具结果
    /// 一起从模型投影里持久剔除。
    /// </summary>
    /// <remarks>
    /// 工具结果就在投影上下文里就地找，所以无论调用方是本次 run 还是恢复的会话，那一对总是同时被剔除。
    /// 落单的工具结果会被落库，之后每个请求都会被 provider 拒绝（#11227）。
    /// </remarks>
    private void OmitRecoveryAttempt(AssistantMessage message)
    {
        var toolCallIds = new HashSet<string>(
            message.Content.OfType<ToolCallContent>().Select(block => block.Id), StringComparer.Ordinal);
        // 上下文编辑会把投影副本换掉，所以按来源条目也认一遍。
        var entryId = FindPersistedMessageEntryIdFor(message);
        var agentMessages = _agent.Messages;
        var index = -1;
        for (var i = 0; i < agentMessages.Count; i++)
        {
            var candidate = agentMessages[i];
            if (ReferenceEquals(candidate, message)
                || (entryId is not null
                    && _entryIdsByMessage.TryGetValue(candidate, out var box)
                    && box.Id == entryId))
            {
                index = i;
                break;
            }
        }

        var targets = new List<ChatMessage> { message };
        if (index >= 0)
        {
            for (var i = index + 1; i < agentMessages.Count; i++)
            {
                var candidate = agentMessages[i];
                // 工具结果紧跟在发起调用的助手消息之后，遇到下一条助手消息就停。
                if (candidate is AssistantMessage)
                {
                    break;
                }

                if (candidate is ToolResultMessage result && toolCallIds.Contains(result.ToolCallId))
                {
                    targets.Add(result);
                }
            }
        }

        var targetIds = targets.Select(FindPersistedMessageEntryIdFor).ToList();
        var unresolvedProjectedTarget = targets
            .Where((target, targetIndex) => targetIds[targetIndex] is null && agentMessages.Contains(target))
            .Any();
        if (unresolvedProjectedTarget)
        {
            throw new InvalidOperationException(
                "Cannot persist recovery omission because a projected message has no source entry");
        }

        foreach (var targetId in targetIds)
        {
            if (targetId is null)
            {
                continue;
            }

            var editId = SessionManager.AppendContextEdit(targetId, null);
            var entry = SessionManager.GetEntry(editId);
            if (entry is not null)
            {
                Emit(new AgentSessionEvent.EntryAppendedEvent(entry));
            }
        }

        RefreshFinalizedContext();
    }

    // =========================================================================
    // 选择记录与扩展失败事件（TS 612-626 / 1041-1045）
    // =========================================================================

    /// <summary>
    /// 上游 1.5.1 #11451：每次 prompt 前把「实时模型 + 实时思考档位」都记到当前分支上，
    /// 以便 resume 恢复。TS <c>_recordSelection()</c> 拆成 <c>_recordModelSelection</c> +
    /// <c>_recordThinkingLevel</c> 两半，各自带独立守卫。
    /// </summary>
    private void RecordSelection()
    {
        var branch = SessionManager.GetBranch();
        RecordModelSelection(branch);
        RecordThinkingLevel(branch);
    }

    /// <summary>TS <c>_recordModelSelection(branch)</c>（原 _recordSelection 的模型半部）。</summary>
    private void RecordModelSelection(IReadOnlyList<SessionEntry> branch)
    {
        var model = Model;
        if (model is null)
        {
            return;
        }

        var recorded = VirtualModels.GetBranchSelection(
            branch,
            (provider, modelId) => _modelRuntime.GetPhysicalModel(provider, modelId));

        BranchModelSelection? recordedSelection = recorded is { } selection
            ? new BranchModelSelection(selection.Provider, selection.ModelId)
            : null;
        bool? recordedModelIsVirtual = recorded is { } resolved
            ? _modelRuntime.GetPhysicalModel(resolved.Provider, resolved.ModelId) is { } recordedModel
                ? VirtualModels.IsVirtualModel(recordedModel)
                : null
            : null;

        if (!ShouldRecordSelection(
                recordedSelection,
                model.Provider,
                model.Id,
                VirtualModels.IsVirtualModel(model),
                recordedModelIsVirtual))
        {
            return;
        }

        SessionManager.AppendModelChange(model.Provider, model.Id);
    }

    /// <summary>
    /// 上游 1.5.1 #11451：分支上最后一条 <c>thinking_level_change</c> 与实时档位不一致时，
    /// 在当前分支补记实时档位（对比前先按当前模型钳制，避免把 resume 时被钳低的档位
    /// 反写成用户请求的高档位）。`/tree` 导航后之前分支的最新档位不该被恢复。
    /// </summary>
    private void RecordThinkingLevel(IReadOnlyList<SessionEntry> branch)
    {
        var recorded = branch.LastOrDefault(entry => entry is ThinkingLevelChangeEntry);
        if (recorded is not ThinkingLevelChangeEntry thinkingEntry)
        {
            return;
        }

        var recordedLevel = Core.ThinkingLevels.Parse(thinkingEntry.ThinkingLevel);
        if (recordedLevel is not { } level)
        {
            return;
        }

        var availableLevels = GetAvailableThinkingLevels();
        var effective = availableLevels.Contains(level) ? level : ClampThinkingLevel(level, availableLevels);
        if (!ShouldRecordThinkingLevel(effective, ThinkingLevel))
        {
            return;
        }

        SessionManager.AppendThinkingLevelChange(Core.ThinkingLevels.ToText(ThinkingLevel));
    }

    /// <summary>TS <c>_emitSessionCompactFailed(event)</c>（TS 1041-1045）。</summary>
    private Task EmitSessionCompactFailedAsync(
        string reason, string? errorMessage, bool aborted, bool willRetry, bool fromExtension)
    {
        if (!_extensionRunner.HasHandlers(ExtensionEventNames.SessionCompactFailed))
        {
            return Task.CompletedTask;
        }

        return _extensionRunner.EmitAsync(new ExtensionEvent.SessionCompactFailed(
            reason, errorMessage, aborted, willRetry, fromExtension));
    }
}
