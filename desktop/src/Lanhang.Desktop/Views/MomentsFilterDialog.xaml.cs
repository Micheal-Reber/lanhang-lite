using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 过滤设置对话框。改动即时生效，关闭后时间线按新规则重算。
/// </summary>
public sealed partial class MomentsFilterDialog : ContentDialog
{
    public MomentsFilterDialog(MomentsFilterViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        ViewModel.Load();
    }

    public MomentsFilterViewModel ViewModel { get; }

    private void OnAddKeywordClick(object sender, RoutedEventArgs e) =>
        ViewModel.AddKeywordCommand.Execute(null);

    private void OnRemoveKeywordClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string keyword })
        {
            ViewModel.RemoveKeywordCommand.Execute(keyword);
        }
    }

    private void OnUnblockClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BlockedPersonItem person })
        {
            ViewModel.UnblockCommand.Execute(person);
        }
    }
}
