using Lanhang.Core.Models;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 成绩页。code-behind 只负责：首次加载、把 ComboBox 的选中项转交 ViewModel。
/// 统计口径、错误文案、加载状态都在 <see cref="GradesViewModel"/>。
/// </summary>
public sealed partial class GradesPage : Page
{
    private bool _loaded;

    public GradesPage(GradesViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public GradesViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;
        await ViewModel.InitializeAsync();
    }

    private void OnTermSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // ComboBox.SelectedItem 是 object，x:Bind 双向会要求显式转型；这里直接转交更清楚
        if (TermBox.SelectedItem is TermInfo term)
        {
            ViewModel.SelectedTerm = term;
        }
    }
}
