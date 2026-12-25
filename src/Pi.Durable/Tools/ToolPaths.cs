using System.Text;
using System.Text.RegularExpressions;
using Pi.Chord.Context;
using Pi.Durable.Env;

namespace Pi.Durable.Tools;

/// <summary>
/// 工具路径归一与宽松解析。对应 TS <c>tools/path-utils.ts</c>。
/// </summary>
/// <remarks>
/// 上游 1.11.0：写入路径按模型给出的原样解析，不再剥掉前导 <c>@</c>、
/// 也不把 Unicode 空白折成普通空格；读取路径先查原样，再依次查 macOS 变体
/// 与「Unicode 空格改普通空格」后的同等变体。
/// </remarks>
public static partial class ToolPaths
{
    /// <summary>窄不换行空格：macOS 会把 " 9.00 AM" 这类时间里的空格写成它。</summary>
    private const string NarrowNoBreakSpace = "\u202F";

    /// <summary>各种 Unicode 空白字符。对应 TS <c>UNICODE_SPACES</c>。</summary>
    [GeneratedRegex(@"[\u00A0\u2000-\u200A\u202F\u205F\u3000]")]
    private static partial Regex UnicodeSpaces();

    /// <summary>路径里的 <c> (AM).</c> / <c> (PM).</c>（大小写不敏感）。对应 TS 的对应正则。</summary>
    [GeneratedRegex(@" (AM|PM)\.", RegexOptions.IgnoreCase)]
    private static partial Regex Meridiem();

    /// <summary>单引号（含左右弯引号）。</summary>
    [GeneratedRegex("'")]
    private static partial Regex Apostrophe();

    /// <summary>工具路径按原样返回（上游 1.11.0：保留 <c>@</c> 与 Unicode 空格）。</summary>
    public static string NormalizeToolPath(string path) => path;

    /// <summary>把工具路径解析为绝对路径（失败即抛出）。对应 TS <c>resolveWriteToolPath</c>。</summary>
    public static async Task<string> ResolveToolPathAsync(IExecutionEnv env, string path, Context context)
        => (await env.AbsolutePathAsync(NormalizeToolPath(path), context).ConfigureAwait(false)).GetOrThrow();

    private static IEnumerable<string> MacOsVariants(string path)
    {
        var decomposed = path.Normalize(NormalizationForm.FormD);
        yield return path;
        // 替换 `" AM."`/`" PM."` 为 `"\u202FAM."`/`"\u202FPM."`（不能在窄不换行空格前再多插一个 ASCII 空格）。
        yield return Meridiem().Replace(path, $"{NarrowNoBreakSpace}$1.");
        yield return decomposed;
        yield return Apostrophe().Replace(path, "\u2019");
        yield return Apostrophe().Replace(decomposed, "\u2019");
    }

    /// <summary>对应 TS <c>forms</c>：原路径的 macOS 变体，紧接「Unicode 空格改普通空格」后的变体。</summary>
    private static IEnumerable<string> Forms(string path)
    {
        var plain = UnicodeSpaces().Replace(path, " ");
        foreach (var variant in MacOsVariants(path)) yield return variant;
        if (plain != path)
        {
            foreach (var variant in MacOsVariants(plain)) yield return variant;
        }
    }

    /// <summary>
    /// 若输入是 <c>file://</c> URL，则对其解码后的路径部分做拼写变体后再按段重编码（ERNDL-1783）。
    /// </summary>
    private static IEnumerable<string> Spellings(string path)
    {
        if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(path, UriKind.Absolute, out var uri)
            && uri.IsFile)
        {
            var local = uri.LocalPath;
            yield return path;
            foreach (var variant in Forms(local))
            {
                if (variant == local) continue;
                yield return new Uri(variant).AbsoluteUri;
            }

            yield break;
        }

        var yielded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var variant in Forms(path))
        {
            if (yielded.Add(variant)) yield return variant;
        }
    }

    /// <summary>
    /// 读取路径的宽松解析：先查原样，再依次查 macOS 变体与普通空格版本，命中第一个存在的写法。
    /// 仅对模型给出的拼写做变体，不污染工作目录本身；无备选拼写时直接返回原样（打开时报告精确错误）。
    /// 对应 TS <c>resolveReadToolPath</c>。
    /// </summary>
    public static async Task<string> ResolveReadToolPathAsync(IExecutionEnv env, string path, Context context)
    {
        var candidates = Spellings(path).ToList();
        var resolved = await ResolveToolPathAsync(env, candidates[0], context).ConfigureAwait(false);
        if (candidates.Count <= 1) return resolved;

        var writtenExists = await env.ExistsAsync(resolved, context).ConfigureAwait(false);
        if (writtenExists.GetOrThrow()) return resolved;

        var seen = new HashSet<string>(StringComparer.Ordinal) { resolved };
        for (var i = 1; i < candidates.Count; i++)
        {
            var candidate = await ResolveToolPathAsync(env, candidates[i], context).ConfigureAwait(false);
            if (!seen.Add(candidate)) continue;
            var exists = await env.ExistsAsync(candidate, context).ConfigureAwait(false);
            if (exists.GetOrThrow()) return candidate;
        }

        return resolved;
    }
}

/// <summary>
/// <see cref="ToolPaths"/> 的可读别名（与 TS 模块名一致）。
/// </summary>
public static class PathUtils
{
    public static string NormalizeToolPath(string path) => ToolPaths.NormalizeToolPath(path);

    public static Task<string> ResolveToolPathAsync(IExecutionEnv env, string path, Context context)
        => ToolPaths.ResolveToolPathAsync(env, path, context);

    public static Task<string> ResolveReadToolPathAsync(IExecutionEnv env, string path, Context context)
        => ToolPaths.ResolveReadToolPathAsync(env, path, context);
}
