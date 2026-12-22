using System.Text.RegularExpressions;

namespace Pi.Tui;

/// <summary>Result of a fuzzy match: whether it matched and the score (lower is better).</summary>
public readonly record struct FuzzyMatch(bool Matches, double Score);

/// <summary>Port of <c>fuzzy.ts</c>: subsequence matching with word-boundary and consecutive bonuses.</summary>
public static partial class Fuzzy
{
    [GeneratedRegex(@"^(?<letters>[a-z]+)(?<digits>[0-9]+)$")]
    private static partial Regex AlphaNumericRegex();

    [GeneratedRegex(@"^(?<digits>[0-9]+)(?<letters>[a-z]+)$")]
    private static partial Regex NumericAlphaRegex();

    [GeneratedRegex(@"[\s\-_./:]")]
    private static partial Regex WordBoundaryRegex();

    /// <summary>上游 1.11.0：查询词前导的至少两个字母或数字的连续段（如 <c>opus55</c> 的 <c>opus</c>）。</summary>
    [GeneratedRegex(@"^(?:[a-z]{2,}|[0-9]{2,})")]
    private static partial Regex AnchorRegex();

    /// <summary>
    /// JS <c>/[\s/]+/</c>. The character class is spelled out because .NET's <c>\s</c> is a
    /// different set from JavaScript's (it includes U+0085 and excludes U+FEFF).
    /// </summary>
    [GeneratedRegex("[\\f\\n\\r\\t\\v\\u0020\\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff/]+")]
    private static partial Regex TokenSplitRegex();

    /// <summary>
    /// TS <c>scorePositions</c>：按命中位置逐个算分（连续命中加分、跳字罚分、词边界加分、越靠后轻微罚分）。
    /// </summary>
    private static double ScorePositions(string textLower, IReadOnlyList<int> positions)
    {
        double score = 0;
        var lastMatchIndex = -1;
        var consecutiveMatches = 0;

        foreach (var i in positions)
        {
            if (lastMatchIndex == i - 1)
            {
                consecutiveMatches++;
                score -= consecutiveMatches * 5;
            }
            else
            {
                consecutiveMatches = 0;
                if (lastMatchIndex >= 0)
                {
                    score += (i - lastMatchIndex - 1) * 2;
                }
            }

            if (i == 0 || WordBoundaryRegex().IsMatch(textLower[i - 1].ToString()))
            {
                score -= 10;
            }

            score += i * 0.1;

            lastMatchIndex = i;
        }

        return score;
    }

    public static FuzzyMatch Match(string query, string text)
    {
        var queryLower = JsString.ToLowerCase(query);
        var textLower = JsString.ToLowerCase(text);

        FuzzyMatch MatchQuery(string normalizedQuery)
        {
            if (normalizedQuery.Length == 0)
            {
                return new FuzzyMatch(true, 0);
            }
            if (normalizedQuery.Length > textLower.Length)
            {
                return new FuzzyMatch(false, 0);
            }

            bool AlignFrom(int start, List<int> target)
            {
                var next = start;
                foreach (var ch in normalizedQuery)
                {
                    var i = textLower.IndexOf(ch, next);
                    if (i == -1) return false;
                    target.Add(i);
                    next = i + 1;
                }
                return true;
            }

            // 贪心对齐：每个 query 字符取上一个命中之后的首次出现。
            var positions = new List<int>(normalizedQuery.Length);
            if (!AlignFrom(0, positions))
            {
                return new FuzzyMatch(false, 0);
            }

            var score = ScorePositions(textLower, positions);

            // 上游 1.11.0：从查询前导字母/数字段（anchor）的每次出现重新贪心对齐并取最优分，
            // 解决 "opus55" 把 o/p 取自 "anthropic"、u 取自 "claude" 而误排 Sonnet 5.5 的问题。
            var anchor = AnchorRegex().Match(normalizedQuery).Value;
            if (anchor.Length == 0) anchor = normalizedQuery;
            for (var start = textLower.IndexOf(anchor, positions[0] + 1, StringComparison.Ordinal);
                 start != -1;
                 start = textLower.IndexOf(anchor, start + 1, StringComparison.Ordinal))
            {
                positions.Clear();
                if (!AlignFrom(start, positions)) break;
                score = Math.Min(score, ScorePositions(textLower, positions));
            }

            if (normalizedQuery == textLower)
            {
                score -= 100;
            }

            return new FuzzyMatch(true, score);
        }

        var primary = MatchQuery(queryLower);
        // 上游 1.11.0：主查询命中时也尝试调换后的字母/数字顺序（"55opus" 作为 "opus55"），
        // 只要调换得分更好（含 +5 偏好）就采用。
        var alphaNumeric = AlphaNumericRegex().Match(queryLower);
        var numericAlpha = NumericAlphaRegex().Match(queryLower);
        string swappedQuery;
        if (alphaNumeric.Success)
        {
            swappedQuery = alphaNumeric.Groups["digits"].Value + alphaNumeric.Groups["letters"].Value;
        }
        else if (numericAlpha.Success)
        {
            swappedQuery = numericAlpha.Groups["letters"].Value + numericAlpha.Groups["digits"].Value;
        }
        else
        {
            return primary;
        }

        var swapped = MatchQuery(swappedQuery);
        if (!swapped.Matches)
        {
            return primary;
        }

        var swappedScore = swapped.Score + 5;
        if (primary.Matches && primary.Score <= swappedScore)
        {
            return primary;
        }

        return new FuzzyMatch(true, swappedScore);
    }

    /// <summary>
    /// Filter and sort items by fuzzy match quality (best matches first).
    /// 上游 1.9.0 #12926：可选 <paramref name="getPenalty"/> 加到每条的匹配分上（越小越好），
    /// 在相近匹配中降权但不隐藏条目（用于模型的 rank）。
    /// </summary>
    public static List<T> Filter<T>(IEnumerable<T> items, string query, Func<T, string> getText,
        Func<T, double>? getPenalty = null)
    {
        var itemList = items.ToList();
        var trimmed = JsString.Trim(query);
        if (trimmed.Length == 0)
        {
            return itemList;
        }

        var tokens = TokenSplitRegex().Split(trimmed).Where(t => t.Length > 0).ToList();
        if (tokens.Count == 0)
        {
            return itemList;
        }

        var results = new List<(T Item, double TotalScore)>();
        foreach (var item in itemList)
        {
            var text = getText(item);
            double totalScore = 0;
            var allMatch = true;

            foreach (var token in tokens)
            {
                var match = Match(token, text);
                if (match.Matches)
                {
                    totalScore += match.Score;
                }
                else
                {
                    allMatch = false;
                    break;
                }
            }

            if (allMatch)
            {
                if (getPenalty is not null) totalScore += getPenalty(item);
                results.Add((item, totalScore));
            }
        }

        return results.OrderBy(r => r.TotalScore).Select(r => r.Item).ToList();
    }
}
