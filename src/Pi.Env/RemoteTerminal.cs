using System.Text;
using System.Text.Json.Nodes;

namespace Pi.Env;

/// <summary>打开终端时的选项。对应 TS <c>TerminalOptions</c>。</summary>
public sealed class TerminalOptions
{
    /// <summary>程序的工作目录；必须存在。</summary>
    public required string Cwd { get; init; }

    /// <summary>程序与参数。缺省是用户的 shell（<c>env</c> 里的 <c>SHELL</c> 或守护进程环境），以登录 shell 启动。</summary>
    public IReadOnlyList<string>? Argv { get; init; }

    /// <summary>追加到守护进程环境；<see cref="InheritEnv"/> 为 false 时是全部环境。<c>TERM</c> 放这里。</summary>
    public IReadOnlyDictionary<string, string>? Env { get; init; }

    public bool? InheritEnv { get; init; }

    public required int Cols { get; init; }

    public required int Rows { get; init; }

    /// <summary>终端的原始输出，按顺序。</summary>
    public required Action<byte[]> OnData { get; init; }
}

/// <summary>终端前台状态类别。对应 TS <c>TerminalForeground["kind"]</c>。</summary>
public enum TerminalForegroundKind
{
    /// <summary>程序自身在前台（例如 shell 停在提示符）。</summary>
    Program,

    /// <summary>程序启动的子作业在前台（例如编辑器）。</summary>
    Job,

    /// <summary>系统无法判断（如 Windows，无进程组概念）。</summary>
    Unknown,
}

/// <summary>
/// 终端的前台状态：程序本身（<see cref="TerminalForegroundKind.Program"/>）、其启动的作业
/// （<see cref="TerminalForegroundKind.Job"/>，带进程组 id 与组长名），或无法判断
/// （<see cref="TerminalForegroundKind.Unknown"/>）。对应 TS v1.11.0 <c>TerminalForeground</c>。
/// </summary>
public readonly record struct TerminalForeground(
    TerminalForegroundKind Kind,
    long Pid = 0,
    string? Name = null)
{
    /// <summary>兼容构造：表示前台作业。</summary>
    public TerminalForeground(long pid, string? name)
        : this(TerminalForegroundKind.Job, pid, name)
    {
    }

    public static TerminalForeground Program { get; } = new(TerminalForegroundKind.Program);

    public static TerminalForeground Unknown { get; } = new(TerminalForegroundKind.Unknown);

    public static TerminalForeground Job(long pid, string? name = null) => new(TerminalForegroundKind.Job, pid, name);
}

/// <summary>
/// pi-env 守护进程伪终端里的一个程序。程序退出、<see cref="Close"/> 杀掉它，或连接丢失（守护进程会杀掉它）时结束。
/// 对应 TS <c>RemoteTerminal</c>。
/// </summary>
public sealed class RemoteTerminal
{
    /// <summary>超过这个长度的输入分几次写入；帧最大 16 MiB。对应 TS <c>WRITE_CHUNK</c>。</summary>
    private const int WriteChunk = 1024 * 1024;

    private readonly Connection _connection;
    private readonly long _id;
    private readonly long _session;
    private readonly CancellationTokenSource _abort;

    internal RemoteTerminal(
        Connection connection, long id, long session, long pid, Task<long> exited, CancellationTokenSource abort)
    {
        _connection = connection;
        _id = id;
        _session = session;
        _abort = abort;
        Pid = pid;
        Exited = exited;
    }

    public long Pid { get; }

    /// <summary>退出码；<see cref="Close"/> 之后以守护进程的错误结束。</summary>
    public Task<long> Exited { get; }

    /// <summary>发送输入；终端已结束后输入被丢弃。</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        for (var offset = 0; offset < data.Length; offset += WriteChunk)
        {
            var chunk = data.Slice(offset, Math.Min(WriteChunk, data.Length - offset)).ToArray();
            Fire("ptyWrite", new JsonObject(), chunk);
        }
    }

    /// <summary>发送输入（字符串按 UTF-8 编码）。</summary>
    public void Write(string data) => Write(Encoding.UTF8.GetBytes(data));

    /// <summary>改变尺寸；程序会收到 <c>SIGWINCH</c>。</summary>
    public void Resize(int cols, int rows)
        => Fire("ptyResize", new JsonObject { ["cols"] = cols, ["rows"] = rows }, null);

    /// <summary>杀掉程序及其会话内的所有进程。</summary>
    public void Close() => _abort.Cancel();

    /// <summary>
    /// 查询终端当前前台状态（程序本身、前台作业或 unknown）。兼容 v1.11.0 带 <c>kind</c> 的新协议与旧版
    /// <c>foreground</c> 包装格式。终端结束后抛出。对应 TS <c>foreground()</c>。
    /// </summary>
    public async Task<TerminalForeground> ForegroundStateAsync()
    {
        var reply = await RequestAsync(
            "ptyForeground", new JsonObject { ["target"] = _id }, null, _abort.Token).ConfigureAwait(false);
        return ParseForegroundReply(reply.Json);
    }

    /// <summary>
    /// 程序不在前台时终端里的前台作业；程序自己在前台或无法判断时为 <see langword="null"/>。
    /// 保留原有可空返回签名以兼容调用方，底层已支持 v1.11.0 协议。
    /// </summary>
    public async Task<TerminalForeground?> ForegroundAsync()
    {
        var state = await ForegroundStateAsync().ConfigureAwait(false);
        return state.Kind == TerminalForegroundKind.Job ? state : null;
    }

    /// <summary>解析 <c>ptyForeground</c> 应答：优先读取 v1.11.0 <c>kind</c> 字段，无则回退旧版 <c>foreground</c>。</summary>
    internal static TerminalForeground ParseForegroundReply(JsonObject json)
    {
        if (EnvJson.Str(json, "kind") is { } kind)
        {
            if (kind == "job")
            {
                var pid = EnvJson.Long(json, "pid") ?? 0;
                var name = EnvJson.Str(json, "name");
                return TerminalForeground.Job(pid, string.IsNullOrEmpty(name) ? null : name);
            }

            return kind == "unknown" ? TerminalForeground.Unknown : TerminalForeground.Program;
        }

        if (json["foreground"] is JsonObject legacy)
        {
            var pid = EnvJson.Long(legacy, "pid") ?? 0;
            var name = EnvJson.Str(legacy, "name");
            return TerminalForeground.Job(pid, string.IsNullOrEmpty(name) ? null : name);
        }

        return TerminalForeground.Program;
    }

    private void Fire(string op, JsonObject json, byte[]? payload)
    {
        _ = RequestAsync(op, json, payload, _abort.Token).ContinueWith(
            static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    private Task<Reply> RequestAsync(string op, JsonObject json, byte[]? payload, CancellationToken signal)
    {
        json["target"] = _id;
        return _connection.RequestAsync(op, json, new RequestOptions
        {
            Session = _session,
            Signal = signal,
            Payload = payload,
        });
    }
}

/// <summary>在 <paramref name="connection"/> 背后守护进程的新伪终端里启动一个程序。对应 TS <c>openTerminal()</c>。</summary>
public static class Terminals
{
    private static async Task RequireTerminalsAsync(Connection connection)
    {
        var info = await connection.InfoAsync().ConfigureAwait(false);
        if (info.Os == "windows" && (info.Features is null || !info.Features.Contains("pty", StringComparer.Ordinal)))
        {
            throw new RemoteError(new JsonObject
            {
                ["code"] = "not_supported",
                ["message"] = "The pi-env daemon cannot run terminals on Windows; update it",
            });
        }
    }

    public static async Task<RemoteTerminal> OpenAsync(Connection connection, TerminalOptions options)
    {
        await RequireTerminalsAsync(connection).ConfigureAwait(false);
        var abort = new CancellationTokenSource();
        var started = new TaskCompletionSource<RemoteTerminal>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitCode = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id = 0;
        long session = 0;

        var json = new JsonObject
        {
            ["cwd"] = options.Cwd,
            ["cols"] = options.Cols,
            ["rows"] = options.Rows,
        };
        if (options.Argv is { } argv)
        {
            var items = new JsonArray();
            foreach (var argument in argv) items.Add(argument);
            json["argv"] = items;
        }

        if (options.Env is { } environment)
        {
            var members = new JsonObject();
            foreach (var (key, value) in environment) members[key] = value;
            json["env"] = members;
        }

        if (options.InheritEnv is { } inherit) json["inheritEnv"] = inherit;

        var request = connection.RequestAsync("pty", json, new RequestOptions
        {
            Signal = abort.Token,
            OnStart = (requestId, requestSession) =>
            {
                id = requestId;
                session = requestSession;
            },
            OnEvent = (eventJson, payload) =>
            {
                var kind = eventJson["kind"]?.GetValue<string>();
                if (kind == "output")
                {
                    try
                    {
                        options.OnData(payload);
                    }
                    catch
                    {
                        // 调用方的回调异常不外传给传输层。
                    }
                }
                else if (kind == "started")
                {
                    var pid = eventJson["pid"]?.GetValue<long>() ?? 0;
                    started.TrySetResult(new RemoteTerminal(connection, id, session, pid, exitCode.Task, abort));
                }
            },
        });

        _ = SettleAsync(request, exitCode, started);
        return await started.Task.ConfigureAwait(false);
    }

    /// <summary>把请求的结果映射成退出码；启动前失败时把异常转交给 open 的等待者。</summary>
    private static async Task SettleAsync(
        Task<Reply> request, TaskCompletionSource<long> exitCode, TaskCompletionSource<RemoteTerminal> started)
    {
        try
        {
            var reply = await request.ConfigureAwait(false);
            var code = reply.Json["exitCode"]?.GetValue<long>() ?? 0;
            exitCode.TrySetResult(code);
        }
        catch (Exception error)
        {
            started.TrySetException(error);
            exitCode.TrySetException(error);
        }
    }
}
