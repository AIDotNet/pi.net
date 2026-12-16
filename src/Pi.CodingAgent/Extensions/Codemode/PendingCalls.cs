using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Pi.Agent.Types;
using Pi.Codemode;
using Pi.CodingAgent.Core.Extensions;

namespace Pi.CodingAgent.Extensions.Codemode;

/// <summary>
/// 一次 codemode 执行期间，脚本启动时仍 pending 的命名空间及其状态。
/// 对应上游 d3a56cf94 <c>createPendingCalls</c> / <c>waitForPending</c> / <c>namedNamespaces</c>。
/// </summary>
internal sealed class PendingCalls
{
    private const int PendingWaitMs = 60_000;
    private const int MissingToolList = 10;

    private readonly IReadOnlyList<PendingNamespace> _entries;
    private readonly ConcurrentDictionary<PendingNamespace, bool> _outcomes = new();
    private readonly ConcurrentDictionary<PendingNamespace, string> _reasons = new();

    public PendingCalls(IReadOnlyList<PendingNamespace> entries)
    {
        _entries = entries;
        foreach (var entry in entries) _ = ObserveAsync(entry);
    }

    private async Task ObserveAsync(PendingNamespace entry)
    {
        try
        {
            await entry.Ready.ConfigureAwait(false);
            _outcomes[entry] = true;
        }
        catch (Exception error)
        {
            _outcomes[entry] = false;
            _reasons[entry] = error.Message;
        }
    }

    public IReadOnlyList<string> Names => [.. _entries.Select(entry => entry.Namespace.Name)];

    /// <summary>已停止 pending 的数量；目录据此判断是否需要重建。</summary>
    public int SettledCount => _outcomes.Count;

    /// <summary>仍未就绪的命名空间（列出在 codemode 段为 connecting）。</summary>
    public IReadOnlyList<ToolNamespace> StillPending() =>
        [.. _entries.Where(entry => !_outcomes.ContainsKey(entry)).Select(entry => entry.Namespace)];

    /// <summary>等待点名的命名空间停止 pending，最多一分钟；不抛它们自身的失败，只看是否结束。</summary>
    public async Task WaitFor(IEnumerable<string> names, CancellationToken signal)
    {
        var waiting = _entries
            .Where(entry => names.Contains(entry.Namespace.Name) && !_outcomes.ContainsKey(entry))
            .Select(entry => entry.Ready)
            .ToList();
        if (waiting.Count == 0) return;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(signal);
        linked.CancelAfter(PendingWaitMs);
        try
        {
            await Task.WhenAny(Task.WhenAll(waiting.Select(SwallowAsync)),
                Task.Delay(Timeout.InfiniteTimeSpan, linked.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!signal.IsCancellationRequested)
        {
            // 一分钟到：由调用方按 outcomes 给出「仍在连接」的提示。
        }
    }

    /// <summary>调用名所属的 pending 条目；沙箱只会按 pending 命名空间名调用。</summary>
    public PendingNamespace? EntryFor(string name)
    {
        var ns = CodemodeNames.PendingNamespaceOf(name, Names);
        return ns is null ? null : _entries.FirstOrDefault(entry => entry.Namespace.Name == ns);
    }

    /// <summary>调用一个尚未就绪的工具失败时的原因：区分失败/仍在连接/无此工具（列出已有工具）。</summary>
    public string Unavailable(string name, PendingNamespace entry, IReadOnlyList<string> toolsUnderNamespace)
    {
        var ns = entry.Namespace.Name;
        if (_outcomes.TryGetValue(entry, out var ok))
        {
            if (!ok)
            {
                return $"Tool \"{name}\" is not available: {ns} failed to connect: "
                    + (_reasons.TryGetValue(entry, out var reason) ? reason : "unknown error");
            }
            if (toolsUnderNamespace.Count == 0)
            {
                return $"Tool \"{name}\" is not available: {ns} has no tools";
            }
            var listed = string.Join(", ", toolsUnderNamespace.Take(MissingToolList))
                + (toolsUnderNamespace.Count > MissingToolList ? ", ..." : "");
            return $"Tool \"{name}\" is not available: {ns} has no such tool. Its tools: {listed}";
        }
        return $"Tool \"{name}\" is not available: {ns} is still connecting after a minute";
    }

    /// <summary>
    /// 发现类调用点名的命名空间：api("blender") / api("blender.render") /
    /// describeTool("mcp__blender__render") / searchTools(..., { namespace })。
    /// 跨命名空间搜索不点名任何命名空间。
    /// </summary>
    public IReadOnlyList<string> NamedNamespaces(string global, IReadOnlyList<JsonNode?> args)
    {
        var named = new List<string>();
        void ByName(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            var wanted = LooseName(text);
            foreach (var entry in _entries)
            {
                var aliases = new[] { entry.Namespace.Name }
                    .Concat(entry.Namespace.Aliases ?? [])
                    .Select(LooseName);
                if (aliases.Any(alias => wanted == alias || wanted.StartsWith(alias + "__")))
                {
                    named.Add(entry.Namespace.Name);
                }
            }
        }
        switch (global)
        {
            case "api":
                foreach (var arg in args)
                {
                    if (arg is JsonObject obj) ByName(GetStringValue(obj["namespace"]));
                    else ByName(GetStringValue(arg));
                }
                break;
            case "searchTools":
                if (args.Count > 1 && args[1] is JsonObject search) ByName(GetStringValue(search["namespace"]));
                break;
            case "describeTool":
            case "describeNamespace":
                if (args.Count > 0) ByName(GetStringValue(args[0]));
                break;
        }
        return named.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>跨命名空间搜索仍可立刻回答，但要说明哪些命名空间没搜到。</summary>
    public string ConnectingNote()
    {
        var still = StillPending();
        return still.Count == 0
            ? ""
            : $" (not searched, still connecting: {string.Join(", ", still.Select(ns => ns.Name))})";
    }

    /// <summary>TS discovery.ts looseName：. / 换 __、转标识符、小写、去 mcp__ 前缀。</summary>
    private static string LooseName(string text)
    {
        var replaced = new System.Text.StringBuilder();
        foreach (var c in text.Trim())
        {
            if (c is '.' or '/') replaced.Append("__");
            else replaced.Append(c);
        }
        var name = CodemodeNames.ToCodemodeIdentifier(replaced.ToString()).ToLowerInvariant();
        return name.StartsWith("mcp__", StringComparison.Ordinal) ? name[5..] : name;
    }

    private static string? GetStringValue(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static async Task SwallowAsync(Task task)
    {
        try { await task.ConfigureAwait(false); } catch { }
    }
}
