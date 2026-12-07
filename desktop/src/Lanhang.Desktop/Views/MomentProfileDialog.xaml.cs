using Lanhang.Desktop.ViewModels;

using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 个人主页对话框。
///
/// 用 Dialog 而不是新页面：桌面端的主导航是扁平的（没有返回栈），
/// 从时间线点进一个人的资料，看完应该回到原来的滚动位置 —— 这是 Dialog 天然具备的。
/// </summary>
public sealed partial class MomentProfileDialog : ContentDialog
{
    public MomentProfileDialog(MomentProfileViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public MomentProfileViewModel ViewModel { get; }

    /// <summary>头像加载失败（URL 失效 / 不在校园网）就退回姓名首字，不要留一个空白圆</summary>
    private void OnAvatarFailed(object sender, Microsoft.UI.Xaml.ExceptionRoutedEventArgs e) =>
        ViewModel.AvatarUrl = "";
}
