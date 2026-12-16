namespace Pi.Codemode;

/// <summary>
/// 脚本如何命名工具：脚本用的标识符，以及脚本写的名字如何与工具名匹配。
/// 对应 TS <c>codemode/names.ts</c>（上游 d3a56cf94）。
/// </summary>
public static class CodemodeNames
{
    /// <summary>脚本引用工具时用的标识符（非标识符字符替换成 <c>_</c>）。</summary>
    public static string ToCodemodeIdentifier(string name) => CodemodeIdentifiers.ToCodemodeIdentifier(name);

    /// <summary>
    /// 名字按 code mode 比较的方式：小写、去标点。<c>Delete-File</c>、<c>delete_file</c>、<c>deleteFile</c> 相等。
    /// 沙箱 prelude 用同样规则比较成员。
    /// </summary>
    public static string ComparableName(string name)
    {
        Span<char> buffer = stackalloc char[name.Length];
        var length = 0;
        foreach (var c in name)
        {
            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9') buffer[length++] = lower;
        }
        return new string(buffer[..length]);
    }

    /// <summary>按给定名字解析 <see cref="CodemodeTool"/>：先精确匹配，否则唯一的可比名匹配。</summary>
    public static CodemodeTool? FindToolNamed(IReadOnlyList<CodemodeTool> tools, string name)
        => FindToolNamed(tools, tool => tool.Name, name);

    /// <summary>通用版本：调用方给出从 <typeparamref name="T"/> 取名字的选择器。</summary>
    public static T? FindToolNamed<T>(IReadOnlyList<T> tools, Func<T, string> nameOf, string name) where T : class
    {
        foreach (var tool in tools)
        {
            if (nameOf(tool) == name) return tool;
        }
        var wanted = ComparableName(name);
        T? found = null;
        var count = 0;
        foreach (var tool in tools)
        {
            if (ComparableName(nameOf(tool)) != wanted) continue;
            found = tool;
            count++;
        }
        return count == 1 ? found : null;
    }

    /// <summary>
    /// 调用名所属的 pending 命名空间：<c>namespaces</c> 中最长的、后接 <c>__</c> 的前缀。
    /// 沙箱以命名空间名加脚本原样写的剩余部分调用其工具。
    /// </summary>
    public static string? PendingNamespaceOf(string name, IReadOnlyList<string> namespaces)
    {
        string? found = null;
        foreach (var ns in namespaces)
        {
            if (name.StartsWith(ns + "__", StringComparison.Ordinal)
                && (found is null || ns.Length > found.Length)) found = ns;
        }
        return found;
    }
}
