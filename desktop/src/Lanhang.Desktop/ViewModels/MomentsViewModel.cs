using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>一个人的展示信息（作者 / 点赞人 / 评论人共用）</summary>
public sealed class MomentPerson
{
    public string UserId { get; init; } = "";
    public string Name { get; init; } = "同学";
    public string AvatarUrl { get; init; } = "";

    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    public bool HasNoAvatar => !HasAvatar;

    /// <summary>没有头像时的占位字（姓名首字）</summary>
    public string Initial => Name.Length > 0 ? Name[..1] : "?";
}

/// <summary>一条评论的展示形态（已把 reply_to 翻译成「回复 某某」）</summary>
public sealed class MomentCommentView
{
    public string CommentId { get; init; } = "";
    public string UserId { get; init; } = "";
    public string UserName { get; init; } = "同学";
    public string Content { get; init; } = "";
    public string ReplyToName { get; init; } = "";
    public string TimeText { get; init; } = "";
    public bool IsOwn { get; init; }

    public string Body => string.IsNullOrEmpty(ReplyToName)
        ? Content
        : $"回复 {ReplyToName}：{Content}";
}

/// <summary>
/// 时间线里的一条动态（给界面的扁平模型）。
///
/// 点赞数 / 我的点赞态 / 评论数都是可变的，所以继承 ObservableObject：
/// 点赞后数字要立刻变，而不是等整页刷新。
/// </summary>
public sealed partial class MomentFeedItem : ObservableObject
{
    public string FeedId { get; init; } = "";
    public MomentPerson Author { get; init; } = new();
    public string Text { get; init; } = "";
    public IReadOnlyList<string> MediaUrls { get; init; } = [];
    public IReadOnlyList<MomentCommentView> Comments { get; init; } = [];
    public string TimeText { get; init; } = "";
    public long CreatedAtUnix { get; init; }
    public bool IsOwn { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LikeCountText))]
    [NotifyPropertyChangedFor(nameof(LikeButtonText))]
    private bool likedByMe;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LikeNamesVisible))]
    [NotifyPropertyChangedFor(nameof(LikeCountText))]
    private int likeCount;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasComments))]
    [NotifyPropertyChangedFor(nameof(CommentCountText))]
    private int commentCount;

    [ObservableProperty]
    private string likeNames = "";

    public bool HasLikes => LikeCount > 0 || !string.IsNullOrEmpty(LikeNames);

    /// <summary>点赞行在还没拿到名字时先不显示空"、"</summary>
    public bool LikeNamesVisible => !string.IsNullOrEmpty(LikeNames);

    public bool HasComments => CommentCount > 0 && Comments.Count > 0;

    public bool HasMedia => MediaUrls.Count > 0;

    public bool IsSingleImage => MediaUrls.Count == 1;

    public bool HasManyImages => MediaUrls.Count > 1;

    public string LikeButtonText => LikedByMe ? "取消赞" : "赞";

    public string LikeCountText => LikeCount > 0 ? LikeCount.ToString() : "";

    public string CommentCountText => CommentCount > 0 ? $"评论 {CommentCount}" : "评论";
}

/// <summary>
/// 工作圈页状态：时间线加载 / 无限滚动、点赞、评论、删动态。
///
/// 边界：VM 只管状态与交互，网络全在 MomentsApi，文案全在 VM，界面渲染在 View。
/// </summary>
public sealed partial class MomentsViewModel : ObservableObject
{
    private const int PageSize = 10;

    private readonly MomentsApi _moments;
    private readonly RceApi _rce;
    private readonly Session _session;
    private readonly MomentFilterService _filter;

    /// <summary>userId → 展示信息。一次请求补全整页，不要一个人一个请求。</summary>
    private readonly Dictionary<string, MomentPerson> _people = new();

    /// <summary>时间线数据。必须是 ObservableCollection，否则增删不会刷新 ListView。</summary>
    public ObservableCollection<MomentFeedItem> Feeds { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    [NotifyPropertyChangedFor(nameof(ShowFooterSpinner))]
    private bool isLoadingMore;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string? errorMessage;

    [ObservableProperty]
    private bool hasMore = true;

    /// <summary>被本地过滤掉的总条数（只在界面上提示，不改服务端数据）</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterHint))]
    [NotifyPropertyChangedFor(nameof(HasHidden))]
    private int hiddenCount;

    public bool HasHidden => HiddenCount > 0;

    public string FilterHint => $"已按你的设置隐藏 {HiddenCount} 条";

    public MomentsViewModel(MomentsApi moments, RceApi rce, Session session, MomentFilterService filter)
    {
        _moments = moments;
        _rce = rce;
        _session = session;
        _filter = filter;

        // 自己的名字与头像走同一份缓存，评论/点赞时不至于显示「我（同学）」
        _people[session.UserId] = new MomentPerson
        {
            UserId = session.UserId,
            Name = string.IsNullOrEmpty(session.Name) ? "我" : session.Name,
            AvatarUrl = session.AvatarUrl,
        };
    }

    /// <summary>当前登录用户 id：页面用它打开「我的动态」</summary>
    public string SelfUserId => _session.UserId;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public string EmptyText => HasError ? ErrorMessage ?? "加载失败" : "还没有动态";

    public bool IsEmpty => Feeds.Count == 0;

    public bool ShowEmptyState => !IsLoading && !IsLoadingMore && IsEmpty;

    public bool IsBusy => IsLoading || IsLoadingMore;

    public bool IsInteractive => !IsBusy;

    /// <summary>列表底部的小转圈（翻页时）</summary>
    public bool ShowFooterSpinner => IsLoadingMore;

    // ------------------------------------------------------------------ 加载

    [RelayCommand]
    private Task RefreshAsync() => LoadFirstPageAsync();

    public async Task LoadFirstPageAsync()
    {
        if (IsBusy) return;

        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var feedIds = await _moments.GetTimeLineAsync(null);
            var rawFeeds = feedIds.Count == 0 ? new List<MomentFeed>() : await _moments.GetFeedsAsync(feedIds);
            var items = await BuildItemsAsync(rawFeeds);

            Feeds.Clear();
            HiddenCount = 0;
            foreach (var item in items) Feeds.Add(item);

            HasMore = feedIds.Count >= PageSize;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载工作圈动态失败：{ex.Message}";
        }
        finally
        {
            IsLoading = false;
            RaiseEmptyState();
        }
    }

    /// <summary>滚动到底部时调用；内部自己挡重复请求</summary>
    public async Task LoadMoreIfNeededAsync()
    {
        if (IsBusy || !HasMore || Feeds.Count == 0) return;

        IsLoadingMore = true;

        try
        {
            var lastFeedId = Feeds[^1].FeedId;
            var feedIds = await _moments.GetTimeLineAsync(lastFeedId);

            // 服务端可能回同一批（没有新内容），此时别再追加
            var fresh = feedIds.Where(id => Feeds.All(f => f.FeedId != id)).ToList();
            if (fresh.Count == 0)
            {
                HasMore = false;
                return;
            }

            foreach (var item in await BuildItemsAsync(await _moments.GetFeedsAsync(fresh)))
            {
                Feeds.Add(item);
            }

            HasMore = feedIds.Count >= PageSize;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载更多失败：{ex.Message}";
        }
        finally
        {
            IsLoadingMore = false;
            RaiseEmptyState();
        }
    }

    private void RaiseEmptyState()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    // ------------------------------------------------------------------ 组装

    private async Task<List<MomentFeedItem>> BuildItemsAsync(List<MomentFeed> rawFeeds)
    {
        await EnsurePeopleAsync(rawFeeds);

        var items = new List<MomentFeedItem>();

        foreach (var feed in rawFeeds)
        {
            var likes = (feed.Likes ?? []).Select(l => PersonOf(l.UserId)).ToList();

            var comments = (feed.Comments ?? []).Select(c => new MomentCommentView
            {
                CommentId = c.CommentId ?? "",
                UserId = c.UserId ?? "",
                UserName = PersonOf(c.UserId).Name,
                Content = c.Content ?? "",
                ReplyToName = string.IsNullOrEmpty(c.ReplyTo) ? "" : PersonOf(c.ReplyTo).Name,
                TimeText = c.CreateDt is { } dt
                    ? DateTimeOffset.FromUnixTimeMilliseconds(dt).ToLocalTime().ToString("MM-dd HH:mm")
                    : "",
                IsOwn = c.UserId == _session.UserId,
            }).ToList();

            var createdAt = feed.Comments?.FirstOrDefault()?.CreateDt
                            ?? feed.Likes?.FirstOrDefault()?.CreateDt ?? 0;

            items.Add(new MomentFeedItem
            {
                FeedId = feed.FeedId ?? "",
                Author = PersonOf(feed.UserId),
                Text = FeedContentParser.Text(feed.Content),
                MediaUrls = FeedContentParser.Media(feed.Content),
                Comments = comments,
                LikeCount = likes.Count > 0 ? likes.Count : feed.LikeCount ?? 0,
                LikeNames = string.Join("、", likes.Select(p => p.Name).Where(n => !string.IsNullOrEmpty(n))),
                CommentCount = comments.Count,
                LikedByMe = likes.Any(p => p.UserId == _session.UserId),
                CreatedAtUnix = createdAt,
                TimeText = createdAt > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(createdAt).ToLocalTime().ToString("MM-dd HH:mm")
                    : "",
                IsOwn = feed.UserId == _session.UserId,
            });
        }

        // 本地过滤：屏蔽用户 → 自己 → 失物豁免 → 关键词（顺序在 MomentFilterService 里）
        var visible = items
            .Where(item => !_filter.ShouldHide(item.Author.UserId, item.Text, _session.UserId))
            .ToList();

        if (visible.Count != items.Count)
        {
            HiddenCount += items.Count - visible.Count;
        }

        return visible;
    }

    private MomentPerson PersonOf(string? userId)
    {
        if (string.IsNullOrEmpty(userId)) return new MomentPerson { UserId = "", Name = "同学" };
        if (_people.TryGetValue(userId, out var cached)) return cached;

        var placeholder = new MomentPerson { UserId = userId, Name = "同学" };
        _people[userId] = placeholder;
        return placeholder;
    }

    /// <summary>
    /// 一次性把整页涉及的 userId（作者 + 点赞人 + 评论人 + 被回复人）补成名字与头像。
    ///
    /// 头像来自 `/staffs/batch` 的 `portrait_url`（明文 http，校内可达）。
    /// 桌面上头像不显示，最常见的原因就是这里压根没取 —— 只查了名字。
    /// </summary>
    private async Task EnsurePeopleAsync(List<MomentFeed> rawFeeds)
    {
        var ids = new HashSet<string>();

        foreach (var feed in rawFeeds)
        {
            if (!string.IsNullOrEmpty(feed.UserId)) ids.Add(feed.UserId);

            foreach (var like in feed.Likes ?? [])
            {
                if (!string.IsNullOrEmpty(like.UserId)) ids.Add(like.UserId!);
            }

            foreach (var comment in feed.Comments ?? [])
            {
                if (!string.IsNullOrEmpty(comment.UserId)) ids.Add(comment.UserId!);
                if (!string.IsNullOrEmpty(comment.ReplyTo)) ids.Add(comment.ReplyTo!);
            }
        }

        var missing = ids
            .Where(id => id != _session.UserId)
            .Where(id => !_people.TryGetValue(id, out var p) || (p.Name == "同学" && !p.HasAvatar))
            .ToList();

        if (missing.Count == 0) return;

        try
        {
            foreach (var staff in await _rce.StaffsBatchAsync(missing))
            {
                if (string.IsNullOrEmpty(staff.Id)) continue;

                _people[staff.Id] = new MomentPerson
                {
                    UserId = staff.Id,
                    Name = string.IsNullOrWhiteSpace(staff.Name) ? "同学" : staff.Name,
                    AvatarUrl = staff.ThumbPortrait,
                };
            }
        }
        catch
        {
            // 补名字/头像失败不阻塞时间线：显示「同学」+ 首字占位
        }
    }

    // ------------------------------------------------------------------ 交互

    [RelayCommand]
    private async Task ToggleLikeAsync(MomentFeedItem item)
    {
        if (item is null) return;

        try
        {
            if (item.LikedByMe)
            {
                await _moments.CancelLikeAsync(item.FeedId);
                item.LikedByMe = false;
                item.LikeCount = Math.Max(0, item.LikeCount - 1);
                item.LikeNames = TrimName(item.LikeNames, _session.Name);
            }
            else
            {
                await _moments.LikeAsync(item.FeedId);
                item.LikedByMe = true;
                item.LikeCount += 1;
                item.LikeNames = string.IsNullOrEmpty(item.LikeNames)
                    ? _session.Name
                    : item.LikeNames + "、" + _session.Name;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"点赞失败：{ex.Message}";
        }
    }

    private static string TrimName(string names, string self)
    {
        var parts = names.Split('、', StringSplitOptions.RemoveEmptyEntries)
            .Where(n => n != self)
            .ToList();
        return string.Join("、", parts);
    }

    [RelayCommand]
    private async Task AddCommentAsync(AddCommentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Content)) return;

        try
        {
            await _moments.AddCommentAsync(request.FeedId, request.Content.Trim(), request.ReplyTo);

            var item = Feeds.FirstOrDefault(f => f.FeedId == request.FeedId);
            if (item is not null) item.CommentCount += 1;

            // 评论内容要显示出来：只回刷这一条（服务端会带回完整评论列表）
            await RefreshFeedAsync(request.FeedId);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"评论失败：{ex.Message}";
        }
    }

    /// <summary>单条动态回刷：评论增删后只更新这一条，不动整页</summary>
    public async Task RefreshFeedAsync(string feedId)
    {
        var list = Feeds.ToList();
        var index = list.FindIndex(f => f.FeedId == feedId);
        if (index < 0) return;

        try
        {
            var fresh = await _moments.GetFeedAsync(feedId);
            if (fresh is null) return;

            var rebuilt = (await BuildItemsAsync([fresh])).FirstOrDefault();
            if (rebuilt is null) return;

            // ObservableCollection 没有 Replace，先删后插保持位置
            Feeds.RemoveAt(index);
            Feeds.Insert(index, rebuilt);
        }
        catch
        {
            // 回刷失败不打断当前操作，下一次刷新会带回来
        }
    }

    [RelayCommand]
    private async Task DeletePostAsync(MomentFeedItem item)
    {
        if (item is null || !item.IsOwn) return;

        try
        {
            await _moments.DeleteFeedAsync(item.FeedId);
            Feeds.Remove(item);
            RaiseEmptyState();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"删除动态失败：{ex.Message}";
        }
    }

    public sealed record AddCommentRequest(string FeedId, string Content, string? ReplyTo = null);
}
