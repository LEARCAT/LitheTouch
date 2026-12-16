using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace HandwritingIme.App.Views;

/// <summary>
/// 符号分类导航项的选中态：比较"当前 SymbolPageIndex"与"本项索引"，
/// 相等返回 <see cref="Visibility.Visible"/>，否则返回 <see cref="Visibility.Collapsed"/>。
/// 第一个绑定是 Window.DataContext.SymbolPageIndex，第二个是按钮 Tag（本项索引）。
/// </summary>
public sealed class SymbolCategorySelectedConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length < 2)
        {
            return Visibility.Collapsed;
        }

        var current = values[0] is int i ? i : -1;
        var item = values[1] is int j ? j : -1;
        return current == item ? Visibility.Visible : Visibility.Collapsed;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => Array.Empty<object>();
}
