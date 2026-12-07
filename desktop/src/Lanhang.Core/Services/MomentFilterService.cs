using System.Text.Json;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;

namespace Lanhang.Core.Services;

/// <summary>名单里被屏蔽的人：昵称与头像是**快照**，否则列表只能显示一串 id</summary>
public sealed class BlockedPerson
{
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
}

/// <summary>
/// 工作圈本地过滤（对应 Android 的 MomentsFilterStore + BlockedUserStore）。
///
/// 只影响**本机渲染**：不请求、不上报、不删服务端内容。关掉开关列表就恢复全量。
///
/// 判定顺序（顺序本身就是规则，别调换）：
/// 1. **屏蔽用户优先**：用户点名不想看这个人，不该被任何豁免推翻；
/// 2. **自己发的不过滤**：否则用户会以为自己的动态丢了；
/// 3. **失物招领豁免**：命中「捡到/丢了/招领」等词一律放行；
/// 4. 最后才判关键词。
/// </summary>
public sealed class MomentFilterService
{
    private const string KeywordsKey = "momentsFilterKeywords";
    private const string AdEnabledKey = "momentsFilterAdEnabled";
    private const string BlockedKey = "momentsBlockedUsers";

    /// <summary>
    /// 广告档词表（来自 Android 端对 120 条真实样本的命中统计）。
    /// 默认只开这一档：另外几档（有偿代拿、转让、砍价）实测误伤同学互助内容。
    /// </summary>
    private static readonly string[] AdWords =
    [
        // 卖货话术
        "原价", "福利价", "特惠", "学生价", "领卷", "优惠券", "秒杀", "包邮", "返红包",
        "代购", "开团", "接单", "下单",
        // 兼职刷单
        "兼职", "招募", "日结", "刷单", "代刷", "代考",
        // 引流
        "加vx", "加v", "加微信", "vx",
        // 培训招生
        "招生", "集训", "实训", "训练营",
    ];

    private readonly AppStore _store;

    public MomentFilterService(AppStore store)
    {
        _store = store;
    }

    public bool AdEnabled
    {
        get => _store.GetBool(AdEnabledKey, true);
        set => _store.Set(AdEnabledKey, value);
    }

    /// <summary>自定义关键词（一条规则可以是多个词）</summary>
    public List<string> Keywords
    {
        get => ReadList(KeywordsKey);
    }

    public List<BlockedPerson> BlockedUsers => ReadBlocked();

    public void AddKeyword(string rule)
    {
        var trimmed = (rule ?? "").Trim();
        if (trimmed.Length == 0) return;

        var list = Keywords;
        if (list.Any(k => string.Equals(k, trimmed, StringComparison.OrdinalIgnoreCase))) return;

        list.Add(trimmed);
        WriteList(KeywordsKey, list);
    }

    public void RemoveKeyword(string rule)
    {
        var list = Keywords;
        if (list.RemoveAll(k => string.Equals(k, rule, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            WriteList(KeywordsKey, list);
        }
    }

    public void Block(BlockedPerson person)
    {
        if (string.IsNullOrWhiteSpace(person.UserId)) return;

        var list = BlockedUsers;
        if (list.Any(b => b.UserId == person.UserId)) return;

        list.Add(person);
        WriteBlocked(list);
    }

    public void Unblock(string userId)
    {
        var list = BlockedUsers;
        if (list.RemoveAll(b => b.UserId == userId) > 0)
        {
            WriteBlocked(list);
        }
    }

    public bool IsBlocked(string? userId) =>
        !string.IsNullOrEmpty(userId) && BlockedUsers.Any(b => b.UserId == userId);

    /// <summary>这条动态是否该在本机隐藏</summary>
    public bool ShouldHide(string? authorId, string text, string selfUserId)
    {
        // 1. 屏蔽是「明说」，任何豁免都不能推翻
        if (IsBlocked(authorId)) return true;

        // 2. 自己的内容永远显示
        if (authorId == selfUserId) return false;

        // 3. 失物招领豁免
        if (MomentTextRules.IsProtected(text)) return false;

        // 4. 关键词。
        // 预设档：词之间是「或」（命中任意一个广告词就算广告）；
        // 自定义规则：**一条规则内的多个词是「与」**（「演唱会 门票」不该命中「演唱会很好看」），
        // 规则之间才是「或」。
        if (AdEnabled && MomentTextRules.ContainsAny(text, AdWords)) return true;

        foreach (var rule in Keywords)
        {
            var words = MomentTextRules.SplitRuleWords(rule);
            if (words.Count > 0 && words.All(word => MomentTextRules.NormalizedContains(text, word)))
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------ 存取

    private List<string> ReadList(string key)
    {
        var raw = _store.GetString(key);
        if (string.IsNullOrEmpty(raw)) return [];

        try
        {
            return JsonSerializer.Deserialize<List<string>>(raw, RceJson.Options) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void WriteList(string key, List<string> list) =>
        _store.Set(key, JsonSerializer.Serialize(list, RceJson.Options));

    private List<BlockedPerson> ReadBlocked()
    {
        var raw = _store.GetString(BlockedKey);
        if (string.IsNullOrEmpty(raw)) return [];

        try
        {
            return JsonSerializer.Deserialize<List<BlockedPerson>>(raw, RceJson.Options) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void WriteBlocked(List<BlockedPerson> list) =>
        _store.Set(BlockedKey, JsonSerializer.Serialize(list, RceJson.Options));
}
