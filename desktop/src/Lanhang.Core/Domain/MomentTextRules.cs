using System.Text;

namespace Lanhang.Core.Domain;

/// <summary>
/// 工作圈的文本比较规则（对应 Android 的 MomentTextMatcher）。
///
/// 只做「比较用」的归一化，**不要**拿归一化结果去显示：
/// 它会把全角标点改成半角、连续空白折叠，显示出来就不是用户写的东西了。
/// </summary>
public static class MomentTextRules
{
    /// <summary>单条自定义规则最多几个词：词越多越难命中</summary>
    public const int MaxRuleWords = 4;

    /// <summary>搜索词长度上限（防呆，也避免粘贴整段文章）</summary>
    public const int MaxQueryLength = 30;

    /// <summary>
    /// 失物招领豁免词。
    ///
    /// 真实样本里约 18% 是找东西/还东西的帖子，它们几乎都带手机号和「联系我」，
    /// 与广告的字面特征完全重合。命中这些词一律不过滤 ——
    /// 宁可漏掉一条广告，也不能把「捡到耳机」吞掉（那正是最需要被看见的内容）。
    /// </summary>
    private static readonly string[] Protected =
    [
        "捡到", "捡了", "捡的", "丢了", "丢在", "丢的", "谁的", "失物", "失主",
        "忘拿", "拿错", "落在", "掉在", "领回", "招领", "寻物", "遗失",
    ];

    /// <summary>全角 → 半角、转小写、连续空白折叠成一个空格</summary>
    public static string Normalize(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";

        var builder = new StringBuilder(raw.Length);
        var lastWasSpace = false;

        foreach (var ch in raw)
        {
            var c = ch;

            // 全角 ASCII（！-～）整体左移 0xFEE0；表意空格单独处理
            if (c >= '\uFF01' && c <= '\uFF5E') c = (char)(c - 0xFEE0);
            else if (c == '\u3000') c = ' ';

            c = char.ToLowerInvariant(c);

            var isSpace = c is ' ' or '\n' or '\r' or '\t';
            if (isSpace)
            {
                if (lastWasSpace) continue;
                c = ' ';
                lastWasSpace = true;
            }
            else
            {
                lastWasSpace = false;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>命中失物招领豁免词就返回 true（这条内容不该被过滤）</summary>
    public static bool IsProtected(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        var normalized = Normalize(text);
        return Protected.Any(normalized.Contains);
    }

    /// <summary>文本里是否包含任意一个关键词（都已归一化比较）</summary>
    public static bool ContainsAny(string text, IEnumerable<string> words)
    {
        if (string.IsNullOrEmpty(text) || words is null) return false;

        var normalized = Normalize(text);
        foreach (var word in words)
        {
            if (string.IsNullOrWhiteSpace(word)) continue;
            if (normalized.Contains(Normalize(word))) return true;
        }

        return false;
    }

    /// <summary>单个词的包含判断（两边都归一化）</summary>
    public static bool NormalizedContains(string text, string word)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(word)) return false;
        return Normalize(text).Contains(Normalize(word));
    }

    /// <summary>把一条自定义规则拆成词（逗号/空格/中文逗号分隔，最多 <see cref="MaxRuleWords"/> 个）</summary>
    public static List<string> SplitRuleWords(string rule)
    {
        return rule
            .Split([',', '，', '、', ' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim())
            .Where(w => w.Length > 0)
            .Take(MaxRuleWords)
            .ToList();
    }
}
