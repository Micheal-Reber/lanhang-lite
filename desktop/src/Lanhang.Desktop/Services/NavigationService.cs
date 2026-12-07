using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace Lanhang.Desktop.Services;

/// <summary>
/// 页面导航。
///
/// 为什么不是 `Frame.Navigate(typeof(Page))`：那个 API 要求页面有**无参构造**，
/// 而我们的页面都是构造函数注入 ViewModel 的。这里改成「从容器取实例 → 设为 Frame.Content」，
/// 页面就能保持纯依赖注入。代价是失去 Frame 的返回栈 —— 本应用是扁平导航，不需要。
/// </summary>
public sealed class NavigationService
{
    private Frame? _frame;

    public event EventHandler<Type>? Navigated;

    public Type? CurrentPageType => _frame?.Content?.GetType();

    public void Attach(Frame frame) => _frame = frame;

    public void NavigateTo(Type pageType)
    {
        if (_frame is null)
        {
            throw new InvalidOperationException("NavigationService 尚未 Attach 到 Frame");
        }

        if (_frame.Content?.GetType() == pageType) return;

        _frame.Content = (Page)App.Services.GetRequiredService(pageType);
        Navigated?.Invoke(this, pageType);
    }

    public void NavigateTo<TPage>() where TPage : Page => NavigateTo(typeof(TPage));
}
