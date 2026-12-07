using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Services;

namespace Lanhang.Desktop.ViewModels;

/// <summary>屏蔽名单里的一行（带头像回退用的首字）</summary>
public sealed class BlockedPersonItem
{
    public string UserId { get; init; } = "";
    public string Name { get; init; } = "";
    public string AvatarUrl { get; init; } = "";
    public bool HasAvatar => !string.IsNullOrEmpty(AvatarUrl);
    public bool HasNoAvatar => !HasAvatar;
    public string Initial => Name.Length > 0 ? Name[..1] : "?";
}

/// <summary>
/// 工作圈过滤设置：广告档开关、自定义关键词、屏蔽的人。
///
/// 全部只影响本机显示；每次改动立即落盘并让时间线按新规则重算。
/// </summary>
public sealed partial class MomentsFilterViewModel : ObservableObject
{
    private readonly MomentFilterService _filter;

    [ObservableProperty]
    private bool adEnabled = true;

    [ObservableProperty]
    private string newKeyword = "";

    [ObservableProperty]
    private bool hasBlocked;

    /// <summary>规则变了，时间线需要重新过滤</summary>
    public event EventHandler? Changed;

    public MomentsFilterViewModel(MomentFilterService filter)
    {
        _filter = filter;
        Load();
    }

    public ObservableCollection<string> Keywords { get; } = new();

    public ObservableCollection<BlockedPersonItem> Blocked { get; } = new();

    public bool HasKeywords => Keywords.Count > 0;

    public bool HasNoKeywords => Keywords.Count == 0;

    public bool HasNoBlocked => Blocked.Count == 0;

    private bool _loading;

    public void Load()
    {
        _loading = true;

        AdEnabled = _filter.AdEnabled;

        Keywords.Clear();
        foreach (var keyword in _filter.Keywords) Keywords.Add(keyword);

        Blocked.Clear();
        foreach (var person in _filter.BlockedUsers)
        {
            Blocked.Add(new BlockedPersonItem
            {
                UserId = person.UserId,
                Name = person.Name,
                AvatarUrl = person.AvatarUrl,
            });
        }

        HasBlocked = Blocked.Count > 0;

        _loading = false;

        OnPropertyChanged(nameof(HasKeywords));
        OnPropertyChanged(nameof(HasNoKeywords));
        OnPropertyChanged(nameof(HasNoBlocked));
    }

    partial void OnAdEnabledChanged(bool value)
    {
        if (_loading) return;
        _filter.AdEnabled = value;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void AddKeyword()
    {
        var rule = NewKeyword?.Trim() ?? "";
        if (rule.Length == 0) return;

        _filter.AddKeyword(rule);
        NewKeyword = "";
        Load();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RemoveKeyword(string keyword)
    {
        _filter.RemoveKeyword(keyword);
        Load();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Unblock(BlockedPersonItem person)
    {
        if (person is null) return;

        _filter.Unblock(person.UserId);
        Load();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>屏蔽某人（时间线卡片上「不看此人」用）</summary>
    public void Block(string userId, string name, string avatarUrl)
    {
        if (string.IsNullOrWhiteSpace(userId)) return;

        _filter.Block(new BlockedPerson { UserId = userId, Name = name, AvatarUrl = avatarUrl });
        Load();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
