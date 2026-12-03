namespace Pi.Durable;

/// <summary>
/// 可信数字分配 / 解码边界上的 ID 品牌施加。对应 TS <c>ids.ts</c>：
/// TS 的 <c>idFromNumber</c> / <c>seqFromNumber</c> 是类型层品牌擦除；
/// C# 的强类型 ID 需要显式构造，故收敛到静态工厂（storage / 反序列化边界使用）。
/// </summary>
public static class DurableIds
{
    /// <summary>从可信数字构造对话 ID。</summary>
    public static Types.ConversationId ConversationId(long value) => Types.ConversationId.From(value);

    /// <summary>从可信数字构造条目 ID。</summary>
    public static Types.EntryId EntryId(long value) => Types.EntryId.From(value);

    /// <summary>从可信数字构造任务 ID。</summary>
    public static Types.TaskId<TResult> TaskId<TResult>(long value) => Types.TaskId<TResult>.From(value);

    /// <summary>从可信数字构造提交 ID。</summary>
    public static Types.SubmissionId SubmissionId(long value) => Types.SubmissionId.From(value);

    /// <summary>从可信数字构造文档 ID。</summary>
    public static Types.DocumentId DocumentId(long value) => Types.DocumentId.From(value);

    /// <summary>从可信数字构造提交序列。</summary>
    public static Types.Seq Seq(long value) => Types.Seq.From(value);

    /// <summary>身份字符串的种类，决定它是否可以为空。</summary>
    public enum Identity
    {
        TaskKind,
        RequestId,
        DocumentKind,
        DocumentKey,
    }

    /// <summary>种类的显示名（错误消息用）。</summary>
    public static string IdentityName(Identity identity) => identity switch
    {
        Identity.TaskKind => "Task kind",
        Identity.RequestId => "Request ID",
        Identity.DocumentKind => "Document kind",
        _ => "Document key",
    };

    /// <summary>
    /// <paramref name="value"/> 不能作为 <paramref name="identity"/> 的原因；可以时返回 null。
    /// 后端把身份保存为纯文本：孤立代理项在部分 SQLite 绑定里变成 U+FFFD，Chord 的存储拒绝 NUL；
    /// 空的请求 ID / 文档键会与「没有」的 <c>""</c> 混淆。
    /// </summary>
    public static string? IdentityProblem(Identity identity, string value)
    {
        var name = IdentityName(identity);
        if (value.Length == 0 && (identity is Identity.RequestId or Identity.DocumentKey))
        {
            return $"{name} must not be empty";
        }
        if (value.AsSpan().IndexOf('\0') >= 0 || !IsWellFormed(value))
        {
            return $"{name} {Escape(value)} contains a lone surrogate or NUL";
        }
        return null;
    }

    /// <summary>身份不合法时抛 <see cref="TypeError"/> 等价的 <see cref="ArgumentException"/>。</summary>
    public static void CheckIdentity(Identity identity, string value)
    {
        if (IdentityProblem(identity, value) is { } problem)
        {
            throw new ArgumentException(problem);
        }
    }

    /// <summary>读取文档地址前校验 kind/key：后端把它们存为纯文本，不合法的身份不能拿去匹配记录。</summary>
    public static void CheckDocumentAddress(string kind, string? key)
    {
        CheckIdentity(Identity.DocumentKind, kind);
        if (key is not null) CheckIdentity(Identity.DocumentKey, key);
    }

    /// <summary>把孤立代理项替换成 U+FFFD（JS <c>String.prototype.toWellFormed</c>）。</summary>
    public static string ToWellFormed(string value)
    {
        if (IsWellFormed(value)) return value;
        var builder = new System.Text.StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (char.IsHighSurrogate(current) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                builder.Append(current).Append(value[index + 1]);
                index++;
            }
            else if (char.IsSurrogate(current))
            {
                builder.Append('\uFFFD');
            }
            else
            {
                builder.Append(current);
            }
        }
        return builder.ToString();
    }

    private static bool IsWellFormed(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var current = value[index];
            if (char.IsHighSurrogate(current))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1])) return false;
                index++;
            }
            else if (char.IsLowSurrogate(current))
            {
                return false;
            }
        }
        return true;
    }

    private static string Escape(string value)
        => $"\"{string.Concat(value.Select(character =>
            char.IsControl(character) || char.IsSurrogate(character) ? $"\\u{(int)character:x4}" : character.ToString()))}\"";
}
