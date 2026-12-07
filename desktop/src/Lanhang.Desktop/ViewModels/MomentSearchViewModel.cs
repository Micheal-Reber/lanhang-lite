using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Domain;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>搜索结果的一条（只读，够看就行）</summary>
public sealed class MomentSearchItem
{
    public string FeedId { get; init; } = "";
    public string UserId { get; init; } = "";
    public string AuthorName { get; init; } = "同学";
    public string Text { get; init; } = "";
    public string TimeText { get; init; } = "";
}

/// <summary>
/// 工作圈搜索。
///
/// 🔴 服务端**没有搜索接口**（融云圈 SDK 里一个 search 端点都没有），
/// 所以只能「翻时间线 + 本地匹配」：每轮取 50 条 id、批量拉正文、在文本里找词。
/// 因此必须让用户看见「已经翻了多少条」——搜索深度是真实成本，不能假装是全库搜索。
///
/// 多词查询按**全部命中**处理（与 Android 的 matchesAll 一致），
/// 但失物招领豁免不参与搜索：用户明确在搜「耳机」，就该搜得到。
/// </summary>
public sealed partial class MomentSearchViewModel : ObservableObject
{
    private const int BatchSize = 50;
    private const int DefaultDepth = 200;
    private const int DeeperStep = 200;

    private readonly MomentsApi _moments;
    private readonly MomentFilterService _filter;
    private readonly RceApi _rce;
    private readonly Session _session;

    /// <summary>已经翻到的时间线游标（最后一条 feed_id）</summary>
    private string? _cursor;

    /// <summary>已扫描的条数，用于「已翻 N 条」提示</summary>
    private int _scanned;

    /// <summary>本次搜索的目标深度</summary>
    private int _depth = DefaultDepth;

    [ObservableProperty]
    private string query = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string statusText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;

    [ObservableProperty]
    private bool canSearchDeeper;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool isEmpty = true;

    public MomentSearchViewModel(MomentsApi moments, MomentFilterService filter, RceApi rce, Session session)
    {
        _moments = moments;
        _filter = filter;
        _rce = rce;
        _session = session;
    }

    public ObservableCollection<MomentSearchItem> Results { get; } = new();

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsInteractive => !IsBusy;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool ShowEmptyState => !IsBusy && IsEmpty && Results.Count == 0 && !string.IsNullOrEmpty(Query);

    [RelayCommand]
    private async Task SearchAsync()
    {
        var words = MomentTextRules.SplitRuleWords(Query);
        if (words.Count == 0)
        {
            ErrorMessage = "请输入要搜索的内容";
            return;
        }

        if (Query.Length > MomentTextRules.MaxQueryLength)
        {
            ErrorMessage = $"关键词太长（最多 {MomentTextRules.MaxQueryLength} 个字）";
            return;
        }

        // 重新搜索：重置游标与结果
        _cursor = null;
        _scanned = 0;
        _depth = DefaultDepth;
        Results.Clear();
        ErrorMessage = null;
        IsEmpty = true;

        await ScanAsync(words);
    }

    [RelayCommand]
    private async Task SearchDeeperAsync()
    {
        var words = MomentTextRules.SplitRuleWords(Query);
        if (words.Count == 0) return;

        _depth += DeeperStep;
        await ScanAsync(words);
    }

    /// <summary>把命中的动态变成列表项：一次性批量补作者名，不要一条一个请求</summary>
    private async Task FillResultsAsync(List<(MomentFeed Feed, string Text)> hits)
    {
        var names = new Dictionary<string, string>();

        var ids = hits.Select(h => h.Feed.UserId ?? "")
            .Where(id => !string.IsNullOrEmpty(id) && id != _session.UserId)
            .Distinct()
            .ToList();

        if (ids.Count > 0)
        {
            try
            {
                foreach (var staff in await _rce.StaffsBatchAsync(ids))
                {
                    if (!string.IsNullOrEmpty(staff.Id))
                    {
                        names[staff.Id] = string.IsNullOrWhiteSpace(staff.Name) ? "同学" : staff.Name;
                    }
                }
            }
            catch
            {
                // 名字取不到就显示「同学」
            }
        }

        foreach (var (feed, text) in hits)
        {
            var userId = feed.UserId ?? "";
            Results.Add(new MomentSearchItem
            {
                FeedId = feed.FeedId ?? "",
                UserId = userId,
                AuthorName = userId == _session.UserId
                    ? _session.Name
                    : (names.TryGetValue(userId, out var name) ? name : "同学"),
                Text = text,
                TimeText = feed.Comments?.FirstOrDefault()?.CreateDt is { } dt
                    ? DateTimeOffset.FromUnixTimeMilliseconds(dt).ToLocalTime().ToString("MM-dd HH:mm")
                    : "",
            });
        }
    }

    private async Task ScanAsync(List<string> words)
    {
        if (IsBusy) return;

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var hits = new List<(MomentFeed Feed, string Text)>();

            while (_scanned < _depth)
            {
                var feedIds = await _moments.GetTimeLineAsync(_cursor, BatchSize);
                if (feedIds.Count == 0)
                {
                    CanSearchDeeper = false;
                    break;
                }

                _cursor = feedIds[^1];
                _scanned += feedIds.Count;

                var feeds = await _moments.GetFeedsAsync(feedIds);
                foreach (var feed in feeds)
                {
                    var text = FeedContentParser.Text(feed.Content);
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    // 多词全部命中才算（与 Android matchesAll 一致）
                    if (!words.All(w => MomentTextRules.NormalizedContains(text, w))) continue;

                    // 屏蔽的人搜也不显示：屏蔽是「明说」，不该被搜索绕过
                    if (_filter.IsBlocked(feed.UserId)) continue;

                    hits.Add((feed, text));
                }

                if (feedIds.Count < BatchSize) break;
            }

            await FillResultsAsync(hits);

            IsEmpty = Results.Count == 0;
            CanSearchDeeper = _scanned >= _depth;

            StatusText = Results.Count > 0
                ? $"已翻 {_scanned} 条，命中 {Results.Count} 条"
                : $"已翻 {_scanned} 条，没有匹配";
        }
        catch (Exception ex)
        {
            ErrorMessage = $"搜索失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(ShowEmptyState));
        }
    }
}
