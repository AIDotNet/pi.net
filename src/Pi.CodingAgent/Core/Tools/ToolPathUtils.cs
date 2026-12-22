using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pi.CodingAgent.Utils;

namespace Pi.CodingAgent.Core.Tools;

/// <summary>Path resolution helpers for the built-in tools. Port of <c>core/tools/path-utils.ts</c>.</summary>
public static partial class ToolPathUtils
{
    private const string NarrowNoBreakSpace = "\u202F";

    [GeneratedRegex(@" (AM|PM)\.", RegexOptions.IgnoreCase)]
    private static partial Regex AmPmRegex();

    private static string TryMacOsScreenshotPath(string filePath) =>
        AmPmRegex().Replace(filePath, $"{NarrowNoBreakSpace}$1.");

    // macOS stores filenames in NFD (decomposed) form, try converting user input to NFD.
    private static string TryNfdVariant(string filePath) => filePath.Normalize(NormalizationForm.FormD);

    // macOS uses U+2019 (right single quotation mark) in screenshot names like "Capture d'écran";
    // users typically type U+0027 (straight apostrophe).
    private static string TryCurlyQuoteVariant(string filePath) => filePath.Replace("'", "\u2019");

    /// <summary>
    /// The TS <c>fileExists</c>: <c>accessSync(path, F_OK)</c> succeeds for directories too, so the
    /// port must accept both files and directories (a bare <see cref="File.Exists(string)"/> would
    /// answer false for a directory, unlike Node).
    /// </summary>
    private static bool FileExists(string filePath) => File.Exists(filePath) || Directory.Exists(filePath);

    /// <summary>The TS <c>pathExists</c> (async): <c>access(path, F_OK)</c> probes existence only.</summary>
    public static Task<bool> PathExistsAsync(string filePath) =>
        Task.FromResult(File.Exists(filePath) || Directory.Exists(filePath));

    /// <summary>
    /// Expand a user-supplied path (tilde, file URL). 上游 1.11.0：不再剥掉前导 <c>@</c>，
    /// 也不再把 Unicode 空格改成 ASCII 空格（<c>@types/global.d.ts</c>、<c>会議　メモ.md</c> 按原样）。
    /// </summary>
    public static string ExpandPath(string filePath) =>
        Paths.NormalizePath(filePath, new PathInputOptions());

    /// <summary>Resolve a path relative to the given cwd. Handles ~ expansion and absolute paths.</summary>
    public static string ResolveToCwd(string filePath, string cwd) =>
        Paths.ResolvePath(filePath, cwd, new PathInputOptions());

    /// <summary>上游 <c>UNICODE_SPACES</c>：<c>[\u00A0\u2000-\u200A\u202F\u205F\u3000]</c>。
    /// 只替换这些 Unicode 空格，不碰 tab / 换行 / 行分隔符等其它空白字符。</summary>
    [GeneratedRegex(@"[\u00A0\u2000-\u200A\u202F\u205F\u3000]")]
    private static partial Regex UnicodeSpacesRegex();

    private static string TryPlainSpacesVariant(string filePath)
        => UnicodeSpacesRegex().Replace(filePath, " ");

    /// <summary>按上游 1.11.0 顺序枚举回退拼写：原样 → macOS 变体 → 普通空格及其变体。</summary>
    private static IEnumerable<string> FallbackVariants(string resolved)
    {
        var plain = TryPlainSpacesVariant(resolved);
        string[] roots = plain == resolved ? [resolved] : [resolved, plain];
        foreach (var root in roots)
        {
            foreach (var variant in MacOsVariants(root))
            {
                if (variant != resolved) yield return variant;
            }
        }
    }

    private static IEnumerable<string> MacOsVariants(string root)
    {
        yield return TryMacOsScreenshotPath(root);
        var nfd = TryNfdVariant(root);
        yield return nfd;
        yield return TryCurlyQuoteVariant(root);
        yield return TryCurlyQuoteVariant(nfd);
    }

    /// <summary>
    /// Resolve a path for reading, trying the macOS screenshot variants when the literal path does
    /// not exist: AM/PM narrow no-break space, NFD, curly quote, and NFD + curly quote.
    /// </summary>
    public static string ResolveReadPath(string filePath, string cwd)
    {
        var resolved = ResolveToCwd(filePath, cwd);
        if (FileExists(resolved)) return resolved;
        foreach (var variant in FallbackVariants(resolved))
        {
            if (FileExists(variant)) return variant;
        }
        return resolved;
    }

    /// <summary>Async twin of <see cref="ResolveReadPath"/>.</summary>
    public static async Task<string> ResolveReadPathAsync(string filePath, string cwd)
    {
        var resolved = ResolveToCwd(filePath, cwd);
        if (await PathExistsAsync(resolved).ConfigureAwait(false)) return resolved;
        foreach (var variant in FallbackVariants(resolved))
        {
            if (await PathExistsAsync(variant).ConfigureAwait(false)) return variant;
        }
        return resolved;
    }
}
