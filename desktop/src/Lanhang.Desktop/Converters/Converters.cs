using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace Lanhang.Desktop.Converters;

/// <summary>bool → Visibility。true 显示、false 折叠。</summary>
public sealed partial class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is Visibility.Visible;
}

/// <summary>bool（是否为警告）→ InfoBar 的严重级别。</summary>
public sealed partial class BoolToInfoBarSeverityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? InfoBarSeverity.Warning : InfoBarSeverity.Error;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is InfoBarSeverity.Warning;
}

/// <summary>非空字符串 → Visible。用于「有正文才显示那一行」。</summary>
public sealed partial class TextToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

/// <summary>bool 取反 → Visibility（true 隐藏、false 显示）</summary>
public sealed partial class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        value is not Visibility.Visible;
}

/// <summary>
/// string（URL） → ImageSource。
///
/// 🔴 必须有这个：`x:Bind` 是**编译期**绑定，`string` → `ImageSource` 不会自动转换，
/// 结果是 Source 静默为 null（界面空白但没有任何报错）。
/// 经典 `{Binding}` 反而能显示，因为它在运行时走类型转换器 —— 同一个 URL 在时间线能显示、
/// 在资料页显示不出来，就是这个区别造成的。
/// </summary>
public sealed partial class StringToImageSourceConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is not string url || string.IsNullOrWhiteSpace(url)) return null;

        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(uri)
            : null;
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
