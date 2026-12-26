namespace Pi.Ai.Providers;

/// <summary>
/// 合作方 provider 的展示顺序，与模型目录无关。对应 TS <c>@earendil-works/pi-ai/providers/preferred</c>。
/// </summary>
public static class PreferredProviders
{
    /// <summary>优先合作方 id，越靠前越优先。</summary>
    public static readonly string[] PreferredProviderIds = ["radius", "openrouter"];

    public static bool IsPreferredProvider(string providerId)
        => PreferredProviderIds.Contains(providerId, StringComparer.Ordinal);

  /// <summary>优先合作方在前（按 <see cref="PreferredProviderIds"/> 顺序），其余按名称排序。</summary>
    public static int CompareProviders(IProviderSummary a, IProviderSummary b)
    {
        var rankA = PreferredRank(a.Id);
        var rankB = PreferredRank(b.Id);
        if (rankA != rankB) return rankA.CompareTo(rankB);
        return string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
    }

    public static int CompareByIdName(string idA, string nameA, string idB, string nameB)
    {
        var rankA = PreferredRank(idA);
        var rankB = PreferredRank(idB);
        if (rankA != rankB) return rankA.CompareTo(rankB);
        return string.Compare(nameA, nameB, StringComparison.CurrentCulture);
    }

    private static int PreferredRank(string providerId)
    {
        for (var i = 0; i < PreferredProviderIds.Length; i++)
        {
            if (PreferredProviderIds[i] == providerId) return i;
        }

        return PreferredProviderIds.Length;
    }
}

/// <summary>仅需 id/name 的排序视图，避免 PreferredProviders 依赖完整 <see cref="Pi.Ai.Models.IProvider"/>。</summary>
public interface IProviderSummary
{
    string Id { get; }

    string Name { get; }
}