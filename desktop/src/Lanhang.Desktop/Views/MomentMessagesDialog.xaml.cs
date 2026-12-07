using System;
using Lanhang.Desktop.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Views;

/// <summary>
/// 互动消息对话框。打开即加载，看完清本地红点。
/// </summary>
public sealed partial class MomentMessagesDialog : ContentDialog
{
    public MomentMessagesDialog(MomentMessagesViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();

        Opened += async (_, _) => await ViewModel.LoadAsync();
    }

    public MomentMessagesViewModel ViewModel { get; }
}
