using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>一条互动消息（谁赞了 / 谁评论了）</summary>
public sealed class MomentMessageItem
{
    public string MessageId { get; init; } = "";
    public string FeedId { get; init; } = "";
    public string UserName { get; init; } = "同学";
    public string AvatarUrl { get; init; } = "";
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    public bool HasNoAvatar => !HasAvatar;
    public string Initial => UserName.Length > 0 ? UserName[..1] : "?";
    public string ActionText { get; init; } = "";
    public string Content { get; init; } = "";
    public bool HasContent => !string.IsNullOrWhiteSpace(Content);
    public string TimeText { get; init; } = "";
}

/// <summary>
/// 互动消息列表（工作圈里「谁赞了我 / 谁评论了我」）。
///
/// 服务端未读状态由官方客户端维护，没有可靠的「标已读」写接口，
/// 所以这里只做两件事：拉历史、拉未读数做红点。
/// </summary>
public sealed partial class MomentMessagesViewModel : ObservableObject
{
    private readonly MomentsApi _moments;
    private readonly RceApi _rce;
    private readonly Session _session;

    private readonly Dictionary<string, (string Name, string Avatar)> _people = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string? errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnreadText))]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    private int unreadCount;

    public MomentMessagesViewModel(MomentsApi moments, RceApi rce, Session session)
    {
        _moments = moments;
        _rce = rce;
        _session = session;
    }

    public ObservableCollection<MomentMessageItem> Items { get; } = new();

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public string EmptyText => HasError ? ErrorMessage ?? "加载失败" : "还没有互动消息";

    public bool ShowEmptyState => !IsBusy && Items.Count == 0;

    public bool IsInteractive => !IsBusy;

    public bool HasUnread => UnreadCount > 0;

    /// <summary>「互动消息」/「互动消息 3」</summary>
    public string UnreadText => UnreadCount > 0 ? $"互动消息 {UnreadCount}" : "互动消息";

    /// <summary>只拉未读数（进工作圈页时调用，成本很小）</summary>
    public async Task RefreshUnreadAsync()
    {
        try
        {
            var unread = await _moments.GetUnreadMessagesAsync();
            UnreadCount = unread.Count;
        }
        catch
        {
            // 红点失败不影响主流程
        }
    }

    public async Task LoadAsync()
    {
        if (IsBusy) return;

        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var messages = await _moments.GetHistoryMessagesAsync(null);
            var people = await ResolvePeopleAsync(messages);

            Items.Clear();
            foreach (var message in messages)
            {
                var person = people.TryGetValue(message.UserId ?? "", out var p) ? p : ("同学", "");
                var createdAt = message.CreateDt ?? 0;

                Items.Add(new MomentMessageItem
                {
                    MessageId = message.MessageId ?? "",
                    FeedId = message.FeedId ?? "",
                    UserName = person.Item1,
                    AvatarUrl = person.Item2,
                    ActionText = message.IsComment ? "评论了你的动态" : "赞了你的动态",
                    Content = message.CommentContent ?? "",
                    TimeText = createdAt > 0
                        ? DateTimeOffset.FromUnixTimeMilliseconds(createdAt).ToLocalTime().ToString("MM-dd HH:mm")
                        : "",
                });
            }

            // 看过即清红点（本地计数，服务端没有可用的写接口）
            UnreadCount = 0;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载互动消息失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(ShowEmptyState));
        }
    }

    private async Task<Dictionary<string, (string, string)>> ResolvePeopleAsync(List<InteractionMessage> messages)
    {
        var ids = messages
            .Select(m => m.UserId ?? "")
            .Where(id => !string.IsNullOrEmpty(id) && id != _session.UserId)
            .Distinct()
            .Where(id => !_people.ContainsKey(id))
            .ToList();

        if (ids.Count > 0)
        {
            try
            {
                foreach (var staff in await _rce.StaffsBatchAsync(ids))
                {
                    if (string.IsNullOrEmpty(staff.Id)) continue;
                    _people[staff.Id] = (
                        string.IsNullOrWhiteSpace(staff.Name) ? "同学" : staff.Name,
                        staff.ThumbPortrait);
                }
            }
            catch
            {
                // 取不到就显示「同学」
            }
        }

        _people[_session.UserId] = (_session.Name, _session.AvatarUrl);
        return _people.ToDictionary(kv => kv.Key, kv => (kv.Value.Name, kv.Value.Avatar));
    }
}
