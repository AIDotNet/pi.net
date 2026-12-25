using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pi.CodingAgent.Utils;

namespace Pi.CodingAgent.Core.Tools;

/// <summary>One spelling of a path a tool was given, and where it places. Port of <c>PathCandidate</c>.</summary>
public sealed record PathCandidate(string Spelling, string AbsolutePath);

/// <summary>Outcome of <see cref="ToolPathUtils.FindExistingAsync{T}"/>. Port of <c>PathLookup&lt;T&gt;</c>.</summary>
public abstract record PathLookup<T>
{
    private PathLookup() { }

    /// <summary>Single spelling: nothing was probed; the tool's own check answers.</summary>
    public sealed record Unchecked(PathCandidate Candidate) : PathLookup<T>;

    /// <summary>A spelling matched the probe.</summary>
    public sealed record Found(PathCandidate Candidate, T Answer) : PathLookup<T>;

    /// <summary>No spelling matched; carries the written candidate and the first absence error if any.</summary>
    public sealed record Missing(PathCandidate Candidate, Exception? Absence = null) : PathLookup<T>;

    /// <summary>Probing failed with a non-absence error (e.g. EACCES, ENOTDIR).</summary>
    public sealed record Failed(PathCandidate Candidate, Exception Error) : PathLookup<T>;
}

/// <summary>Outcome of <see cref="ToolPathUtils.FindFileAsync"/>. Port of <c>FileLookup</c>.</summary>
public abstract record FileLookup
{
    private FileLookup() { }

    public sealed record Ok(PathCandidate Candidate) : FileLookup;

    public sealed record Failed(PathCandidate Candidate, Exception? Error) : FileLookup;
}

/// <summary>Path resolution helpers for the built-in tools. Port of <c>core/tools/path-utils.ts</c> (v1.11.0 ERNDL-1783).</summary>
public static partial class ToolPathUtils
{
    private const string NarrowNoBreakSpace = "\u202F";

    [GeneratedRegex(@" (AM|PM)\.", RegexOptions.IgnoreCase)]
    private static partial Regex AmPmRegex();

    [GeneratedRegex(@"[\u00A0\u2000-\u200A\u202F\u205F\u3000]")]
    private static partial Regex UnicodeSpacesRegex();

    private static string TryMacOsScreenshotPath(string filePath) =>
        AmPmRegex().Replace(filePath, $"{NarrowNoBreakSpace}$1.");

    private static string TryNfdVariant(string filePath) => filePath.Normalize(NormalizationForm.FormD);

    private static string TryCurlyQuoteVariant(string filePath) => filePath.Replace("'", "\u2019");

    private static string TryPlainSpacesVariant(string filePath) =>
        UnicodeSpacesRegex().Replace(filePath, " ");

    /// <summary>The TS <c>pathExists</c> (async): <c>access(path, F_OK)</c> probes existence only.</summary>
    public static Task<bool> PathExistsAsync(string filePath) =>
        Task.FromResult(File.Exists(filePath) || Directory.Exists(filePath));

    /// <summary>
    /// Expand a user-supplied path (tilde, file URL). 上游 1.11.0：不再剥掉前导 <c>@</c>，
    /// 也不再把 Unicode 空格改成 ASCII 空格。
    /// </summary>
    public static string ExpandPath(string filePath) =>
        Paths.NormalizePath(filePath, new PathInputOptions());

    /// <summary>Resolve a path relative to the given cwd, as written: what <c>write</c> creates.</summary>
    public static string ResolveToCwd(string filePath, string cwd) =>
        Paths.ResolvePath(filePath, cwd, new PathInputOptions());

    private static string[] Variants(string filePath)
    {
        var decomposed = TryNfdVariant(filePath);
        return
        [
            filePath,
            TryMacOsScreenshotPath(filePath),
            decomposed,
            TryCurlyQuoteVariant(filePath),
            TryCurlyQuoteVariant(decomposed),
        ];
    }

    /// <summary>
    /// <c>path</c> 的 5 种变体，紧接其 Unicode 空格替换为普通空格后的 5 种变体（恒为 10 项，
    /// 便于 <see cref="UrlForms"/> 按槽位对齐各路径段）。
    /// </summary>
    private static string[] Forms(string path)
    {
        var original = Variants(path);
        var plain = Variants(TryPlainSpacesVariant(path));
        var combined = new string[original.Length + plain.Length];
        original.CopyTo(combined, 0);
        plain.CopyTo(combined, original.Length);
        return combined;
    }

    /// <summary>
    /// 对 <c>file://</c> URL 逐段解码并做拼写变体，再逐段百分号回写为 URL（保留 host 与盘符 <c>C:</c>）。
    /// 畸形 URL 返回空数组，交由后续解析按原样报错。
    /// </summary>
    private static IReadOnlyList<string> UrlForms(string href)
    {
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || !string.Equals(uri.Scheme, "file", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        string[][] names;
        try
        {
            names = uri.AbsolutePath.Split('/')
                .Select(segment => Forms(Uri.UnescapeDataString(segment)))
                .ToArray();
        }
        catch
        {
            return [];
        }

        if (names.Length == 0 || names[0].Length == 0) return [];
        var formCount = names[0].Length;
        var changed = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var authority = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        var suffix = uri.Query + uri.Fragment;

        for (var form = 1; form < formCount; form++)
        {
            var anyChanged = false;
            for (var i = 0; i < names.Length; i++)
            {
                if (!string.Equals(names[i][form], names[i][0], StringComparison.Ordinal))
                {
                    anyChanged = true;
                    break;
                }
            }

            if (!anyChanged) continue;
            var encodedSegments = new string[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                encodedSegments[i] = Uri.EscapeDataString(names[i][form])
                    .Replace("%3A", ":", StringComparison.OrdinalIgnoreCase);
            }

            var variedHref = $"file://{authority}{string.Join('/', encodedSegments)}{suffix}";
            if (seen.Add(variedHref))
            {
                changed.Add(variedHref);
            }
        }

        return changed;
    }

    private static IEnumerable<string> Spellings(string filePath)
    {
        if (filePath.StartsWith("file://", StringComparison.Ordinal))
        {
            yield return filePath;
            foreach (var form in UrlForms(filePath)) yield return form;
            yield break;
        }

        foreach (var form in Forms(filePath)) yield return form;
    }

    /// <summary>
    /// 上游 1.11.0 <c>readCandidates</c>：只对用户传入的路径本身做拼写变体（绝不变动 <paramref name="cwd"/>
    /// 或家目录），再逐个落到绝对路径并按绝对路径去重；首项恒为原样拼写。
    /// </summary>
    public static IReadOnlyList<PathCandidate> ReadCandidates(string filePath, string cwd)
    {
        var candidates = new List<PathCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var spelling in Spellings(filePath))
        {
            var absolutePath = ResolveToCwd(spelling, cwd);
            if (seen.Add(absolutePath))
            {
                candidates.Add(new PathCandidate(spelling, absolutePath));
            }
        }

        return candidates;
    }

    /// <summary>
    /// 判断异常是否代表「路径不存在」（ENOENT）；<c>ENOTDIR</c>（父级是普通文件）与权限拒绝不是缺失。
    /// </summary>
    public static bool IsAbsence(Exception error, string? probedPath = null)
    {
        if (error is FileNotFoundException)
        {
            return !error.Message.Contains("ENOTDIR", StringComparison.Ordinal);
        }

        if (error is DirectoryNotFoundException)
        {
            if (!string.IsNullOrEmpty(probedPath) && HasRegularFileAncestor(probedPath))
            {
                return false;
            }

            return !error.Message.Contains("ENOTDIR", StringComparison.Ordinal);
        }

        return error.Message.Contains("ENOENT", StringComparison.Ordinal);
    }

    private static bool HasRegularFileAncestor(string path)
    {
        try
        {
            var current = Path.GetDirectoryName(path);
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current)) return true;
                var parent = Path.GetDirectoryName(current);
                if (parent == current) break;
                current = parent;
            }
        }
        catch
        {
            // Ignore malformed path errors when inspecting ancestors.
        }

        return false;
    }

    /// <summary>
    /// 本地文件系统 <c>lstat</c> 探测：普通文件、目录和悬空符号链接都视为条目存在；
    /// 缺失抛 <see cref="FileNotFoundException"/>（ENOENT），非目录祖先或权限不足抛对应非缺失错误。
    /// </summary>
    public static Task<(bool Found, string? Answer)> LocalEntryProbeAsync(string absolutePath)
    {
        if (File.Exists(absolutePath) || Directory.Exists(absolutePath))
        {
            return Task.FromResult<(bool, string?)>((true, "entry"));
        }

        try
        {
            if (new FileInfo(absolutePath).LinkTarget is not null)
            {
                return Task.FromResult<(bool, string?)>((true, "entry"));
            }

            // 调用 GetAttributes 以便识别 ENOTDIR / EACCES（区别于真正的 ENOENT）。
            _ = File.GetAttributes(absolutePath);
            return Task.FromResult<(bool, string?)>((true, "entry"));
        }
        catch (Exception error)
        {
            if (IsAbsence(error, absolutePath))
            {
                throw new FileNotFoundException(
                    $"ENOENT: no such file or directory, lstat '{absolutePath}'", absolutePath, error);
            }

            throw;
        }
    }

    /// <summary>顺序探测候选列表；仅当存在多种拼写时才探测，单拼写直接返回 <see cref="PathLookup{T}.Unchecked"/>。</summary>
    public static async Task<PathLookup<T>> FindExistingAsync<T>(
        IReadOnlyList<PathCandidate> candidates,
        Func<string, Task<(bool Found, T? Answer)>> probe,
        CancellationToken signal = default)
    {
        var written = candidates[0];
        if (candidates.Count == 1)
        {
            return new PathLookup<T>.Unchecked(written);
        }

        Exception? absence = null;
        foreach (var candidate in candidates)
        {
            signal.ThrowIfCancellationRequested();
            (bool Found, T? Answer) outcome;
            try
            {
                outcome = await probe(candidate.AbsolutePath).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                signal.ThrowIfCancellationRequested();
                if (!IsAbsence(error, candidate.AbsolutePath))
                {
                    return new PathLookup<T>.Failed(candidate, error);
                }

                absence ??= error;
                continue;
            }

            signal.ThrowIfCancellationRequested();
            if (outcome.Found)
            {
                return new PathLookup<T>.Found(candidate, outcome.Answer!);
            }
        }

        return new PathLookup<T>.Missing(written, absence);
    }

    /// <summary>
    /// 供 <c>read</c>、<c>edit</c> 与 edit diff 预览共用的文件查找（上游 1.11.0 <c>findFile</c>）。
    /// </summary>
    public static async Task<FileLookup> FindFileAsync(
        IReadOnlyList<PathCandidate> candidates,
        Func<string, CancellationToken, Task> access,
        bool isLocal,
        CancellationToken signal = default)
    {
        var lookup = await FindExistingAsync<string>(
            candidates,
            isLocal
                ? LocalEntryProbeAsync
                : async absolutePath =>
                {
                    await access(absolutePath, signal).ConfigureAwait(false);
                    return (true, "accessible");
                },
            signal).ConfigureAwait(false);

        signal.ThrowIfCancellationRequested();
        switch (lookup)
        {
            case PathLookup<string>.Failed failed:
                return new FileLookup.Failed(failed.Candidate, failed.Error);

            case PathLookup<string>.Missing missing:
                return new FileLookup.Failed(missing.Candidate, missing.Absence);

            case PathLookup<string>.Found found when found.Answer == "accessible":
                return new FileLookup.Ok(found.Candidate);

            case PathLookup<string>.Found found:
                return await VerifyAccessAsync(found.Candidate, access, signal).ConfigureAwait(false);

            case PathLookup<string>.Unchecked uncheckedCandidate:
                return await VerifyAccessAsync(uncheckedCandidate.Candidate, access, signal).ConfigureAwait(false);

            default:
                return await VerifyAccessAsync(candidates[0], access, signal).ConfigureAwait(false);
        }
    }

    private static async Task<FileLookup> VerifyAccessAsync(
        PathCandidate candidate,
        Func<string, CancellationToken, Task> access,
        CancellationToken signal)
    {
        try
        {
            await access(candidate.AbsolutePath, signal).ConfigureAwait(false);
            return new FileLookup.Ok(candidate);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            return new FileLookup.Failed(candidate, error);
        }
    }

    /// <summary>非缺失探测失败时工具报告的统一错误（上游 1.11.0 <c>lookupFailure</c>）。</summary>
    public static InvalidOperationException LookupFailure(PathCandidate candidate, Exception error) =>
        new($"Could not check {candidate.AbsolutePath}: {error.Message}", error);

    /// <summary>
    /// Resolve a path for reading, returning the first candidate that exists locally (or fails with a
    /// non-absence error), otherwise the path as written.
    /// </summary>
    public static string ResolveReadPath(string filePath, string cwd)
    {
        var candidates = ReadCandidates(filePath, cwd);
        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate.AbsolutePath)
                    || Directory.Exists(candidate.AbsolutePath)
                    || new FileInfo(candidate.AbsolutePath).LinkTarget is not null)
                {
                    return candidate.AbsolutePath;
                }

                _ = File.GetAttributes(candidate.AbsolutePath);
                return candidate.AbsolutePath;
            }
            catch (Exception error)
            {
                if (!IsAbsence(error, candidate.AbsolutePath))
                {
                    return candidate.AbsolutePath;
                }
            }
        }

        return candidates[0].AbsolutePath;
    }

    /// <summary>Async twin of <see cref="ResolveReadPath"/>.</summary>
    public static Task<string> ResolveReadPathAsync(string filePath, string cwd) =>
        Task.FromResult(ResolveReadPath(filePath, cwd));
}
