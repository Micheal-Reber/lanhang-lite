using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 搜索动态。回车即搜；结果为空时提示「再往前翻」——
/// 因为服务端没有搜索接口，搜索深度是真实成本，必须让用户知道。
/// </summary>
public sealed partial class MomentSearchDialog : ContentDialog
{
    public MomentSearchDialog(MomentSearchViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        Opened += (_, _) => QueryBox.Focus(FocusState.Programmatic);
    }

    public MomentSearchViewModel ViewModel { get; }

    private void OnSearchClick(object sender, RoutedEventArgs e) =>
        ViewModel.SearchCommand.Execute(null);

    private void OnDeeperClick(object sender, RoutedEventArgs e) =>
        ViewModel.SearchDeeperCommand.Execute(null);

    private void OnQueryKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.SearchCommand.Execute(null);
        }
    }
}
