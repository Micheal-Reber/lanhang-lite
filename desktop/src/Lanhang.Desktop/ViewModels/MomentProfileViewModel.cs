using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Models;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>个人主页里的一条动态（只读展示，交互留在时间线里做）</summary>
public sealed class ProfileFeedItem
{
    public string FeedId { get; init; } = "";
    public string Text { get; init; } = "";
    public string TimeText { get; init; } = "";
    public string FirstMediaUrl { get; init; } = "";
    public bool HasMedia => !string.IsNullOrEmpty(FirstMediaUrl);
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>资料卡里的一行：标签 + 值</summary>
public sealed class ProfileInfoRow
{
    public string Label { get; init; } = "";
    public string Value { get; init; } = "";
}

/// <summary>
/// 个人主页（点工作圈的作者进来）。
///
/// 数据来源两个接口，各管一块：
/// - `POST /staffs/batch` → 姓名、头像、手机、邮箱；
/// - `GET /staffs/{id}` → **纯数字学号**、班级/院系、班主任（batch 里没有这些）。
///
/// 「不看此人」放在这里而不是时间线卡片上：屏蔽是对「这个人」的决定，
/// 应该在看完他的资料后再做，而不是在滚动列表里误触。
/// </summary>
public sealed partial class MomentProfileViewModel : ObservableObject
{
    private readonly MomentsApi _moments;
    private readonly RceApi _rce;
    private readonly Session _session;
    private readonly MomentFilterService _filter;

    private string _userId = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string displayName = "同学";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvatar))]
    [NotifyPropertyChangedFor(nameof(HasNoAvatar))]
    private string avatarUrl = "";

    [ObservableProperty]
    private string initial = "?";

    [ObservableProperty]
    private string subtitle = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool isEmpty = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlockLabel))]
    [NotifyPropertyChangedFor(nameof(IsNotBlocked))]
    private bool isBlocked;

    /// <summary>看的是自己：不显示「不看此人」</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBlock))]
    private bool isSelf;

    /// <summary>屏蔽状态变了（时间线需要重算）</summary>
    public event EventHandler? FilterChanged;

    public MomentProfileViewModel(MomentsApi moments, RceApi rce, Session session, MomentFilterService filter)
    {
        _moments = moments;
        _rce = rce;
        _session = session;
        _filter = filter;
    }

    public ObservableCollection<ProfileFeedItem> Feeds { get; } = new();

    public ObservableCollection<ProfileInfoRow> InfoRows { get; } = new();

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);

    public bool HasNoAvatar => !HasAvatar;

    public bool ShowEmptyState => !IsBusy && IsEmpty;

    /// <summary>自己时不显示屏蔽按钮</summary>
    public bool CanBlock => !IsSelf;

    public bool IsNotBlocked => !IsBlocked;

    public string BlockLabel => IsBlocked ? "解除屏蔽" : "不看此人";

    public async Task LoadAsync(string userId)
    {
        _userId = userId;

        // 同一个 Dialog 实例会被反复复用，每次都要重置
        Feeds.Clear();
        InfoRows.Clear();
        IsEmpty = true;
        IsSelf = userId == _session.UserId;
        ErrorMessage = null;
        DisplayName = "同学";
        AvatarUrl = "";
        Initial = "?";
        Subtitle = "";
        IsBlocked = _filter.IsBlocked(userId);

        IsBusy = true;

        try
        {
            if (IsSelf)
            {
                LoadSelf();
            }
            else
            {
                await LoadOtherAsync(userId);
            }

            await LoadFeedsAsync(userId);
        }
        catch (Exception ex)
        {
            ErrorMessage = $"加载个人主页失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
            IsEmpty = Feeds.Count == 0;
        }
    }

    private void LoadSelf()
    {
        DisplayName = string.IsNullOrEmpty(_session.Name) ? "我" : _session.Name;
        AvatarUrl = _session.AvatarUrl;
        Subtitle = "这是你自己";

        if (!string.IsNullOrEmpty(_session.Username))
        {
            InfoRows.Add(new ProfileInfoRow { Label = "学号", Value = _session.Username });
        }

        OnPropertyChanged(nameof(HasAvatar));
        OnPropertyChanged(nameof(HasNoAvatar));
    }

    private async Task LoadOtherAsync(string userId)
    {
        // 1) batch：大图头像、手机、邮箱
        var staff = (await _rce.StaffsBatchAsync([userId])).FirstOrDefault();

        if (staff is not null)
        {
            DisplayName = string.IsNullOrWhiteSpace(staff.Name) ? "同学" : staff.Name;
            AvatarUrl = staff.ThumbPortrait;

            if (!string.IsNullOrWhiteSpace(staff.Mobile))
            {
                InfoRows.Add(new ProfileInfoRow { Label = "手机", Value = staff.Mobile });
            }

            if (!string.IsNullOrWhiteSpace(staff.Email))
            {
                InfoRows.Add(new ProfileInfoRow { Label = "邮箱", Value = staff.Email });
            }
        }

        // 2) 详情：纯数字学号、班级/院系、班主任（batch 不带这些）
        StaffDetail? detail = null;
        try
        {
            detail = await _rce.StaffDetailAsync(userId);
        }
        catch
        {
            // 详情接口挂了不影响主页基本功能
        }

        if (detail is not null)
        {
            if (staff is null && !string.IsNullOrWhiteSpace(detail.Name))
            {
                DisplayName = detail.Name!;
            }


            if (!string.IsNullOrWhiteSpace(detail.PureStaffNo))
            {
                InfoRows.Add(new ProfileInfoRow { Label = "学号", Value = detail.PureStaffNo });
            }

            if (!string.IsNullOrWhiteSpace(detail.DepartName))
            {
                InfoRows.Add(new ProfileInfoRow { Label = "班级 / 院系", Value = detail.DepartName });
            }

        }

        Subtitle = InfoRows.FirstOrDefault(r => r.Label == "班级 / 院系")?.Value ?? "";

        Initial = DisplayName.Length > 0 ? DisplayName[..1] : "?";
        OnPropertyChanged(nameof(HasAvatar));
        OnPropertyChanged(nameof(HasNoAvatar));
    }

    private async Task LoadFeedsAsync(string userId)
    {
        var feedIds = await _moments.GetUserTimeLineAsync(userId, null);
        if (feedIds.Count == 0) return;

        foreach (var feed in await _moments.GetFeedsAsync(feedIds))
        {
            var media = FeedContentParser.Media(feed.Content);
            var createdAt = feed.Comments?.FirstOrDefault()?.CreateDt
                            ?? feed.Likes?.FirstOrDefault()?.CreateDt ?? 0;

            Feeds.Add(new ProfileFeedItem
            {
                FeedId = feed.FeedId ?? "",
                Text = FeedContentParser.Text(feed.Content),
                TimeText = createdAt > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(createdAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                    : "",
                FirstMediaUrl = media.FirstOrDefault() ?? "",
            });
        }
    }

    /// <summary>屏蔽 / 解除屏蔽（只在资料页用）</summary>
    [RelayCommand]
    private void ToggleBlock()
    {
        if (IsSelf || string.IsNullOrEmpty(_userId)) return;

        if (IsBlocked)
        {
            _filter.Unblock(_userId);
        }
        else
        {
            _filter.Block(new BlockedPerson
            {
                UserId = _userId,
                Name = DisplayName,
                AvatarUrl = AvatarUrl,
            });
        }

        IsBlocked = _filter.IsBlocked(_userId);
        FilterChanged?.Invoke(this, EventArgs.Empty);
    }
}
