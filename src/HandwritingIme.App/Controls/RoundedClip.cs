using System.Windows;
using System.Windows.Media;

namespace HandwritingIme.App.Controls;

/// <summary>
/// 圆角裁剪附加属性。
///
/// WPF 的 <c>ClipToBounds</c> 只裁矩形，不会裁圆角：Border 设了 CornerRadius 之后，
/// 内部的直角子元素（白色背景的 ScrollViewer / ItemsControl / 画布等）仍会从圆角外侧溢出来，
/// 表现为“圆角处有灰色直角边框”。这里用 RectangleGeometry 按实际尺寸生成圆形裁剪。
///
/// 用法：<c>controls:RoundedClip.Radius="8"</c>。带阴影的容器请把阴影放在外层，
/// 裁剪放在内层（Clip 会把 Effect 的阴影一起裁掉）。
/// </summary>
public static class RoundedClip
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
        "Radius",
        typeof(double),
        typeof(RoundedClip),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender, OnRadiusChanged));

    private static readonly DependencyProperty IsHookedProperty = DependencyProperty.RegisterAttached(
        "IsHooked",
        typeof(bool),
        typeof(RoundedClip),
        new PropertyMetadata(false));

    public static double GetRadius(DependencyObject element)
        => element is null ? 0 : (double)element.GetValue(RadiusProperty);

    public static void SetRadius(DependencyObject element, double value)
    {
        NmCompat.ThrowIfNull(element);
        element.SetValue(RadiusProperty, value);
    }

    private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        if (!(bool)element.GetValue(IsHookedProperty))
        {
            element.SetValue(IsHookedProperty, true);
            element.SizeChanged += (_, _) => Apply(element);
        }

        Apply(element);
    }

    private static void Apply(FrameworkElement element)
    {
        var radius = GetRadius(element);
        if (radius <= 0 || element.ActualWidth <= 0 || element.ActualHeight <= 0)
        {
            element.Clip = null;
            return;
        }

        // 半径不能超过短边的一半，否则几何会退化成异常形状。
        var effective = Math.Min(radius, Math.Min(element.ActualWidth, element.ActualHeight) / 2);
        var geometry = new RectangleGeometry(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight),
            effective,
            effective);
        geometry.Freeze();
        element.Clip = geometry;
    }
}
