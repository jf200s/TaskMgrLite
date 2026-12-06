using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TaskMgrLite.Converters;

/// <summary>
/// null 或空字符串 -&gt; Collapsed，否则 Visible。
/// 性能页 CPU 卡片用它隐藏读取失败/未启用的温度·功耗小字：没有数据就直接消失，绝不显示错误码。
/// </summary>
public sealed class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
