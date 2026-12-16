using System.Diagnostics;
using System.Text;
using Pi.Mcp.Protocol;

namespace Pi.Mcp.Transports;

/// <summary>
/// stdio 传输选项。对应 TS <c>StdioTransportOptions</c>。
/// </summary>
public sealed record StdioTransportOptions
{
    /// <summary>可执行文件（或 PATH 上的命令名）。</summary>
    public required string Command { get; init; }

    public IReadOnlyList<string>? Args { get; init; }

    /// <summary>子进程工作目录（缺省继承）。</summary>
    public string? Cwd { get; init; }

    /// <summary>附加环境变量。</summary>
    public IReadOnlyDictionary<string, string>? Env { get; init; }

    /// <summary>是否继承宿主环境（缺省 true；false 时只保留 <see cref="Env"/>）。</summary>
    public bool InheritEnv { get; init; } = true;

    /// <summary><c>pipe</c>（默认，缓冲并回调）或 <c>inherit</c>（直接继承宿主 stderr）。</summary>
    public string Stderr { get; init; } = "pipe";

    /// <summary>stderr 原始块回调（仅 <c>pipe</c> 模式）。对应 TS <c>onStderr</c>。</summary>
    public Action<string>? OnStderr { get; init; }

    /// <summary>单条消息字节上限（缺省 16 MiB）。</summary>
    public int MaxMessageBytes { get; init; } = TransportDefaults.MaxMessageBytes;

    /// <summary>stderr 滚动缓冲字节上限（缺省 64 KiB）。</summary>
    public int MaxStderrBytes { get; init; } = StdioTransport.DefaultMaxStderrBytes;

    /// <summary>关闭时等待服务器自行退出的毫秒数（缺省 2s）。</summary>
    public int CloseTimeoutMs { get; init; } = StdioTransport.DefaultCloseTimeoutMs;
}

/// <summary>
/// stdio 传输：启动子进程，以"每行一条 JSON-RPC 消息"的方式经 stdin/stdout 通信。
/// 对应 TS <c>transports/stdio.ts</c>：逐字节分行、消息上限、stderr 滚动缓冲、
/// 关闭时先关 stdin 再升级为强制终止。
/// </summary>
public sealed class StdioTransport : TransportEvents, IMcpTransport
{
    public const int DefaultMaxStderrBytes = 64 * 1024;
    public const int DefaultCloseTimeoutMs = 2_000;
    private const int StdinCloseGraceMs = 500;

    private readonly StdioTransportOptions _options;
    // 上游 1.5.1 lines.ts：stdio 与 PipeTransport 共用换行分帧 / 大消息 chunk 累积 / 上限与解析。
    private readonly JsonRpcLineReader _lines;
    private Process? _process;
    private CancellationTokenSource? _readCts;
    private string? _protocolVersion;
    private readonly object _stderrGate = new();
    private byte[] _stderr = [];
    private bool _started;
    private bool _closed;
    private Task? _stdoutPump;
    private Task? _stderrPump;
    private volatile bool _stdoutEof;
    private volatile bool _stderrEof;

    // 上游#12979/#12980：宿主未调 close 就退出时，Windows 也要杀掉包装器启动的整棵进程树。
    private static readonly object LiveServersGate = new();
    private static readonly HashSet<int> LiveServers = new();
    private static int _exitHookInstalled;

    /// <summary>子进程 stderr 的滚动缓冲（最后 <see cref="StdioTransportOptions.MaxStderrBytes"/> 字节）。</summary>
    public string Stderr
    {
        get
        {
            lock (_stderrGate)
            {
                return Encoding.UTF8.GetString(_stderr);
            }
        }
    }

    /// <summary>子进程 pid（未启动时为 null）。</summary>
    public int? Pid => _process?.Id;

    public StdioTransport(StdioTransportOptions options)
    {
        _options = options;
        _lines = new JsonRpcLineReader(new JsonRpcLineReaderOptions
        {
            MaxMessageBytes = options.MaxMessageBytes,
            OnMessage = EmitMessage,
            OnError = EmitError,
        });
    }

    /// <param name="command">可执行文件（或 PATH 上的命令名）。</param>
    /// <param name="args">命令行参数。</param>
    /// <param name="env">附加环境变量（null 表示继承当前进程环境）。</param>
    /// <param name="workingDirectory">子进程工作目录（缺省继承）。</param>
    public StdioTransport(string command, IReadOnlyList<string>? args = null,
        IReadOnlyDictionary<string, string>? env = null, string? workingDirectory = null)
        : this(new StdioTransportOptions
        {
            Command = command,
            Args = args,
            Env = env,
            Cwd = workingDirectory,
        })
    {
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started) throw new InvalidOperationException("MCP stdio transport already started");
        if (_closed) throw new McpConnectionClosedError("MCP stdio transport is closed");
        _started = true;

        var inheritStderr = string.Equals(_options.Stderr, "inherit", StringComparison.OrdinalIgnoreCase);
        var startInfo = new ProcessStartInfo
        {
            FileName = _options.Command,
            WorkingDirectory = _options.Cwd ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = !inheritStderr,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        if (!inheritStderr) startInfo.StandardErrorEncoding = Encoding.UTF8;

        foreach (var arg in _options.Args ?? []) startInfo.ArgumentList.Add(arg);
        if (!_options.InheritEnv) startInfo.Environment.Clear();
        if (_options.Env is not null)
        {
            foreach (var (key, value) in _options.Env) startInfo.Environment[key] = value;
        }

        var process = Process.Start(startInfo)
            ?? throw new McpError(JsonRpcErrorCodes.InternalError, $"Failed to spawn MCP server process: {_options.Command}");
        _process = process;
        _readCts = new CancellationTokenSource();

        _stdoutPump = PumpStdoutAsync(process, _readCts.Token);
        if (!inheritStderr) _stderrPump = PumpStderrAsync(process, _readCts.Token);

        // Windows 也按 pid 跟踪服务器（taskkill /T 穿不过已退出的 pid，故在 exit 时移除）。
        InstallExitHook();
        var pid = process.Id;
        lock (LiveServersGate) LiveServers.Add(pid);
        process.Exited += (_, _) =>
        {
            lock (LiveServersGate) LiveServers.Remove(pid);
            EmitClose();
        };
        process.EnableRaisingEvents = true;
        if (process.HasExited) EmitClose();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task SendAsync(JsonRpcMessage message, CancellationToken cancellationToken = default)
    {
        if (!_started || _closed) throw new McpConnectionClosedError("MCP stdio transport is closed");
        var process = _process
            ?? throw new McpConnectionClosedError("MCP server is not started");
        if (process.HasExited) throw new McpConnectionClosedError("MCP server process has exited");

        var line = JsonRpc.Serialize(message).ToJsonString() + "\n";
        await process.StandardInput.WriteAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task CloseAsync(CancellationToken cancellationToken = default)
    {
        if (_closed) return;
        _closed = true;
        var process = _process;
        if (process is null)
        {
            EmitClose();
            return;
        }

        var closeTimeout = Math.Max(0, _options.CloseTimeoutMs);
        var grace = Math.Min(StdinCloseGraceMs, closeTimeout);
        var deadlineAt = DateTime.UtcNow.AddMilliseconds(grace + closeTimeout);

        try
        {
            if (process.HasExited)
            {
                try { process.StandardInput.Close(); } catch (InvalidOperationException) { }
                // 上游 1.9.0：服务器自己退出时，包装脚本/助手进程仍可能持有管道活着；
                // 整棵进程树都要终止，否则它们会藏在已退出的 stdio 服务器后面。
                KillTree(process);
            }
            else
            {
                // 规范流程：关 stdin 让服务器自行退出，随后升级为信号/强制终止。
                try { process.StandardInput.Close(); } catch (InvalidOperationException) { }
                if (!await WaitForExitAsync(process, grace, cancellationToken).ConfigureAwait(false))
                {
                    KillTree(process);
                }
            }

            // 上游 11fa0516c / #12979：close 要等 stdout/stderr 真正关闭（对应 Node 的 "close" 事件）。
            // 没有 kill 能触达的残留进程会一直持有管道；等到 deadline 后销毁管道让它结束。
            while (DateTime.UtcNow < deadlineAt && !PipesClosed(process))
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }

            if (!process.HasExited) KillTree(process);
            ForceClosePipes(process);
            _readCts?.Cancel();
            _readCts?.Dispose();
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            ForceClosePipes(process);
        }
        catch (InvalidOperationException)
        {
            // 进程已退出：忽略。
        }
        finally
        {
            if (process.Id is var closedPid)
            {
                lock (LiveServersGate) LiveServers.Remove(closedPid);
            }
            _process = null;
            EmitClose();
        }
    }

    private bool PipesClosed(Process process)
        => (_stdoutEof || _stdoutPump is null)
           && (_stderrEof || _stderrPump is null);

    /// <inheritdoc />
    public void SetProtocolVersion(string version) => _protocolVersion = version;

    private static async Task<bool> WaitForExitAsync(Process process, int timeoutMs, CancellationToken cancellationToken)
    {
        if (timeoutMs <= 0) return process.HasExited;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(timeoutMs);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return process.HasExited;
        }
    }

    private static void InstallExitHook()
    {
        if (Interlocked.Exchange(ref _exitHookInstalled, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) => KillLiveServers();
        }
    }

    /// <summary>
    /// 宿主未正常 close 就退出时杀掉仍在运行的 stdio 服务器树。
    /// 上游 06034b155（#12980）：Windows 用 taskkill /F /T，POSIX 用进程树 kill。
    /// </summary>
    internal static void KillLiveServers()
    {
        int[] pids;
        lock (LiveServersGate) pids = [.. LiveServers];
        if (pids.Length == 0) return;

        if (OperatingSystem.IsWindows())
        {
            var systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            var taskkill = Path.Combine(systemRoot, "System32", "taskkill.exe");
            foreach (var pid in pids)
            {
                try
                {
                    var psi = new ProcessStartInfo(taskkill)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("/F");
                    psi.ArgumentList.Add("/T");
                    psi.ArgumentList.Add("/PID");
                    psi.ArgumentList.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    using var killer = Process.Start(psi);
                    killer?.WaitForExit(2_000);
                }
                catch
                {
                    // 进程可能已退出或 pid 被复用：忽略。
                }
            }
            return;
        }

        foreach (var pid in pids)
        {
            try { Process.GetProcessById(pid).Kill(entireProcessTree: true); }
            catch { }
        }
    }

    /// <summary>仅供测试：注入一个正在运行的服务器 pid，验证宿主退出钩子。</summary>
    internal static void TrackForTests(int pid)
    {
        InstallExitHook();
        lock (LiveServersGate) LiveServers.Add(pid);
    }

    /// <summary>仅供测试：撤销 <see cref="TrackForTests"/> 的跟踪。</summary>
    internal static void UntrackForTests(int pid)
    {
        lock (LiveServersGate) LiveServers.Remove(pid);
    }

    /// <summary>仅供测试：触发一次宿主退出钩子。</summary>
    internal static void KillLiveServersForTests() => KillLiveServers();

    /// <summary>deadline 到达时销毁管道，避免持有 stdout/stderr 的残留进程阻塞关闭。</summary>
    private static void ForceClosePipes(Process process)
    {
        TryDispose(process.StandardInput.BaseStream);
        TryDispose(process.StandardOutput.BaseStream);
        if (process.StartInfo.RedirectStandardError) TryDispose(process.StandardError.BaseStream);
    }

    private static void TryDispose(IDisposable? disposable)
    {
        try { disposable?.Dispose(); } catch { }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (NotSupportedException) { }
    }

    private async Task PumpStdoutAsync(Process process, CancellationToken cancellationToken)
    {
        // 上游 1.5.1 #11761 / lines.ts：换行分帧、大消息 chunk 累积到换行才合并一次、消息上限、
        // CR 修剪、解析失败仅报告、结尾残留按未完成消息报错——全部由共享 JsonRpcLineReader 负责
        // （与 PipeTransport 共用，避免 stdio 与 pipe 各写一份 O(n²) 逻辑）。
        var chunk = new byte[8192];
        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                // ReadStdout 内部会复制未完成分片，可安全传入复用的 chunk 切片。
                _lines.ReadStdout(chunk.AsSpan(0, read).ToArray());
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception error)
        {
            EmitError(error);
        }

        _lines.End();
        EmitClose();
        _stdoutEof = true;
    }

    private async Task PumpStderrAsync(Process process, CancellationToken cancellationToken)
    {
        var chunk = new byte[8192];
        try
        {
            var stream = process.StandardError.BaseStream;
            while (!cancellationToken.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
                if (read == 0) return;
                AppendStderr(chunk.AsSpan(0, read));
                _options.OnStderr?.Invoke(Encoding.UTF8.GetString(chunk, 0, read));
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception error)
        {
            EmitError(error);
        }
        _stderrEof = true;
    }

    /// <summary>追加 stderr 原始字节，只保留最后 <see cref="StdioTransportOptions.MaxStderrBytes"/> 字节。</summary>
    private void AppendStderr(ReadOnlySpan<byte> chunk)
    {
        lock (_stderrGate)
        {
            var limit = Math.Max(0, _options.MaxStderrBytes);
            var combined = new byte[_stderr.Length + chunk.Length];
            _stderr.CopyTo(combined, 0);
            chunk.CopyTo(combined.AsSpan(_stderr.Length));
            _stderr = combined.Length <= limit ? combined : combined[^limit..];
        }
    }
}
