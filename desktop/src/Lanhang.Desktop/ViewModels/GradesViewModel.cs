using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lanhang.Core.Models;
using Lanhang.Core.Repositories;

namespace Lanhang.Desktop.ViewModels;

/// <summary>
/// 成绩页状态：学期列表、成绩明细、三项统计。
///
/// 统计口径刻意区分「全部学分」与「可计算加权分」：
/// 「优 / 良 / 通过」这类非数字成绩不参与加权，否则均分会被算成 0。
/// </summary>
public sealed partial class GradesViewModel : ObservableObject
{
    private readonly GradesRepository _repository;

    /// <summary>加载学期时会把 SelectedTerm 设成当前学期，别让这次赋值再触发一轮请求</summary>
    private bool _suppressTermReload;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInteractive))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? errorMessage;

    [ObservableProperty]
    private string termHint = "正在读取学期…";

    [ObservableProperty]
    private string creditTotal = "—";

    [ObservableProperty]
    private string weightedAverage = "—";

    [ObservableProperty]
    private string courseCount = "—";

    [ObservableProperty]
    private TermInfo? selectedTerm;

    public GradesViewModel(GradesRepository repository)
    {
        _repository = repository;
    }

    public ObservableCollection<TermInfo> Terms { get; } = [];

    public ObservableCollection<GradeItem> Scores { get; } = [];

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool IsInteractive => !IsBusy;

    partial void OnSelectedTermChanged(TermInfo? value)
    {
        if (_suppressTermReload || value is null) return;
        _ = LoadScoresAsync(value);
    }

    /// <summary>页面首次进入时调用（命令本身是 private，避免 View 直接依赖实现细节）</summary>
    public Task InitializeAsync() => LoadAsync();

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var terms = await _repository.GetTermsAsync();
            Terms.Clear();
            foreach (var term in terms) Terms.Add(term);

            var current = terms.FirstOrDefault(t => t.IsCurrent) ?? terms.FirstOrDefault();
            if (current is null)
            {
                TermHint = "服务端没有下发任何学期";
                ClearStats();
                return;
            }

            _suppressTermReload = true;
            SelectedTerm = current;
            _suppressTermReload = false;

            await LoadScoresAsync(current);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (SelectedTerm is { } term)
        {
            await LoadScoresAsync(term);
        }
        else
        {
            await LoadAsync();
        }
    }

    private async Task LoadScoresAsync(TermInfo term)
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = null;

        try
        {
            var scores = await _repository.GetScoresAsync(term.Id ?? "");
            Scores.Clear();
            foreach (var score in scores) Scores.Add(score);

            UpdateStats(scores);
            TermHint = scores.Count == 0
                ? $"{term.Name} · 这个学期还没有成绩（期中属正常）"
                : term.Name ?? "";
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateStats(System.Collections.Generic.List<GradeItem> scores)
    {
        var credits = scores.Sum(g => g.CreditValue);

        var numeric = scores.Where(g => g.NumericScore.HasValue).ToList();
        var numericCredits = numeric.Sum(g => g.CreditValue);
        var weighted = numericCredits > 0
            ? numeric.Sum(g => g.CreditValue * g.NumericScore!.Value) / numericCredits
            : 0;

        CreditTotal = credits.ToString("0.#");
        WeightedAverage = numericCredits > 0 ? weighted.ToString("0.0") : "—";
        CourseCount = scores.Count.ToString();
    }

    private void ClearStats()
    {
        CreditTotal = "—";
        WeightedAverage = "—";
        CourseCount = "—";
    }
}
