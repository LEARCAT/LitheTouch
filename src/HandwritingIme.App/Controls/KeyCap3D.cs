using System;
using System.Windows;
using System.Windows.Media;

namespace HandwritingIme.App.Controls
{
    /// <summary>
    /// 立体键帽的附加属性：每类键（字母/功能/编辑/回车）各自的侧壁实色画刷。
    /// </summary>
    public static class KeyCapAssist
    {
        public static readonly DependencyProperty SideBrushProperty =
            DependencyProperty.RegisterAttached(
                "SideBrush", typeof(Brush), typeof(KeyCapAssist),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

        public static Brush GetSideBrush(DependencyObject obj) => (Brush)obj.GetValue(SideBrushProperty);
        public static void SetSideBrush(DependencyObject obj, Brush value) => obj.SetValue(SideBrushProperty, value);

        public static readonly DependencyProperty SideDarkBrushProperty =
            DependencyProperty.RegisterAttached(
                "SideDarkBrush", typeof(Brush), typeof(KeyCapAssist),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

        public static Brush GetSideDarkBrush(DependencyObject obj) => (Brush)obj.GetValue(SideDarkBrushProperty);
        public static void SetSideDarkBrush(DependencyObject obj, Brush value) => obj.SetValue(SideDarkBrushProperty, value);

        /// <summary>
        /// 贴图键帽之上的半透明色调层：素材是同一张浅粉键帽，靠这层 tint 让功能键 /
        /// 编辑键 / 回车键在藕粉皮肤里加深一档（仍透出贴图高光与侧壁立体感）。
        /// 默认 null（透明），老皮肤无此资源时外观完全不变。
        /// </summary>
        public static readonly DependencyProperty TintBrushProperty =
            DependencyProperty.RegisterAttached(
                "TintBrush", typeof(Brush), typeof(KeyCapAssist),
                new PropertyMetadata(null));

        public static Brush GetTintBrush(DependencyObject obj) => (Brush)obj.GetValue(TintBrushProperty);
        public static void SetTintBrush(DependencyObject obj, Brush value) => obj.SetValue(TintBrushProperty, value);

        /// <summary>
        /// 触摸按下态：触摸事件被窗口 PreviewTouchUp 拦截后不会提升为鼠标事件，
        /// Button.IsPressed 因此不置位、基于 IsPressed 的按压动画在触摸屏不生效。
        /// 由窗口触摸逻辑在按下 / 抬起时手动设置本属性，驱动键帽按下反馈
        /// （Win8+ 下沉动画 / Win7 即时加深色）。
        /// </summary>
        public static readonly DependencyProperty IsTouchPressedProperty =
            DependencyProperty.RegisterAttached(
                "IsTouchPressed", typeof(bool), typeof(KeyCapAssist),
                new PropertyMetadata(false));

        public static bool GetIsTouchPressed(DependencyObject obj) => (bool)obj.GetValue(IsTouchPressedProperty);
        public static void SetIsTouchPressed(DependencyObject obj, bool value) => obj.SetValue(IsTouchPressedProperty, value);
    }

    /// <summary>
    /// 立体键帽底座：用多边形画出顶面向内收的梯形侧壁（左/右/下三面），
    /// 带透视收缩，呈现参考图那种"顶面宽、底部窄"的实体键帽，而非均匀描边。
    /// 键面（Bd）盖在顶面区域，露出的三面梯形即实体侧壁。
    /// 老皮肤 Enabled=False 时不绘制，外观完全不变。
    /// </summary>
    public class KeyCap3D : FrameworkElement
    {
        public static readonly DependencyProperty SideBrushProperty = DependencyProperty.Register(
            nameof(SideBrush), typeof(Brush), typeof(KeyCap3D), new PropertyMetadata(null));
        public Brush SideBrush
        {
            get => (Brush)GetValue(SideBrushProperty);
            set => SetValue(SideBrushProperty, value);
        }

        public static readonly DependencyProperty SideDarkBrushProperty = DependencyProperty.Register(
            nameof(SideDarkBrush), typeof(Brush), typeof(KeyCap3D), new PropertyMetadata(null));
        public Brush SideDarkBrush
        {
            get => (Brush)GetValue(SideDarkBrushProperty);
            set => SetValue(SideDarkBrushProperty, value);
        }

        public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
            nameof(StrokeBrush), typeof(Brush), typeof(KeyCap3D), new PropertyMetadata(null));
        public Brush StrokeBrush
        {
            get => (Brush)GetValue(StrokeBrushProperty);
            set => SetValue(StrokeBrushProperty, value);
        }

        public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
            nameof(StrokeThickness), typeof(double), typeof(KeyCap3D), new PropertyMetadata(0.0));
        public double StrokeThickness
        {
            get => (double)GetValue(StrokeThicknessProperty);
            set => SetValue(StrokeThicknessProperty, value);
        }

        public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
            nameof(CornerRadius), typeof(CornerRadius), typeof(KeyCap3D), new PropertyMetadata(new CornerRadius(6)));
        public CornerRadius CornerRadius
        {
            get => (CornerRadius)GetValue(CornerRadiusProperty);
            set => SetValue(CornerRadiusProperty, value);
        }

        public static readonly DependencyProperty FaceInsetProperty = DependencyProperty.Register(
            nameof(FaceInset), typeof(Thickness), typeof(KeyCap3D), new PropertyMetadata(new Thickness(8)));
        public Thickness FaceInset
        {
            get => (Thickness)GetValue(FaceInsetProperty);
            set => SetValue(FaceInsetProperty, value);
        }

        public static readonly DependencyProperty EnabledProperty = DependencyProperty.Register(
            nameof(Enabled), typeof(bool), typeof(KeyCap3D), new PropertyMetadata(false));
        public bool Enabled
        {
            get => (bool)GetValue(EnabledProperty);
            set => SetValue(EnabledProperty, value);
        }

        // 几何缓存：键帽按压动画 / 主题变色会频繁触发 OnRender，
        // 尺寸未变时复用已冻结的 StreamGeometry，避免每次渲染分配 4 个几何对象。
        private double _cachedWidth = -1;
        private double _cachedHeight = -1;
        private double _cachedInsetX = -1;
        private double _cachedInsetTop = -1;
        private double _cachedInsetBottom = -1;
        private double _cachedRadius = -1;
        private StreamGeometry? _clipGeometry;
        private StreamGeometry? _leftGeometry;
        private StreamGeometry? _rightGeometry;
        private StreamGeometry? _bottomGeometry;
        private Brush? _cachedStrokeBrush;
        private double _cachedStrokeThickness = -1;
        private Pen? _cachedPen;

        protected override void OnRender(DrawingContext dc)
        {
            if (!Enabled || SideBrush == null) return;
            double w = ActualWidth, h = ActualHeight;
            if (w <= 2 || h <= 2) return;

            // 顶面内收量（左右/底部露出的侧壁宽度），与键面 FaceMargin 对应
            double insetX = FaceInset.Left;
            double insetTop = FaceInset.Top;
            double insetBottom = FaceInset.Bottom;
            double r = Math.Min(CornerRadius.TopLeft, Math.Min(w, h) / 2.0);

            if (w != _cachedWidth || h != _cachedHeight ||
                insetX != _cachedInsetX || insetTop != _cachedInsetTop ||
                insetBottom != _cachedInsetBottom || r != _cachedRadius)
            {
                RebuildGeometry(w, h, insetX, insetTop, insetBottom, r);
            }

            if (!ReferenceEquals(StrokeBrush, _cachedStrokeBrush) ||
                StrokeThickness != _cachedStrokeThickness)
            {
                _cachedStrokeBrush = StrokeBrush;
                _cachedStrokeThickness = StrokeThickness;
                _cachedPen = StrokeThickness > 0 && StrokeBrush != null
                    ? new Pen(StrokeBrush, StrokeThickness) { LineJoin = PenLineJoin.Round }
                    : null;
                _cachedPen?.Freeze();
            }

            // 用一个带圆角的宿主几何做 Clip，保证梯形侧壁外缘跟随圆角
            dc.PushClip(_clipGeometry!);
            dc.DrawGeometry(SideBrush, null, _leftGeometry);
            dc.DrawGeometry(SideDarkBrush ?? SideBrush, null, _rightGeometry);
            dc.DrawGeometry(SideDarkBrush ?? SideBrush, null, _bottomGeometry);

            // 外轮廓描边
            if (_cachedPen != null)
            {
                dc.DrawGeometry(null, _cachedPen, _clipGeometry);
            }
        }

        private void RebuildGeometry(double w, double h, double insetX, double insetTop, double insetBottom, double r)
        {
            _cachedWidth = w;
            _cachedHeight = h;
            _cachedInsetX = insetX;
            _cachedInsetTop = insetTop;
            _cachedInsetBottom = insetBottom;
            _cachedRadius = r;

            // 外轮廓（底座底面）与顶面矩形
            var outer = new Rect(0, 0, w, h);
            var top = new Rect(insetX, insetTop, w - 2 * insetX, h - insetTop - insetBottom);

            // 左侧面：外左下 → 顶左下 → 顶左上 → 外左上（梯形）
            var left = new StreamGeometry();
            using (var lc = left.Open())
            {
                lc.BeginFigure(new Point(0, h), true, true);
                lc.LineTo(new Point(top.Left, top.Bottom), true, true);
                lc.LineTo(new Point(top.Left, top.Top), true, true);
                lc.LineTo(new Point(0, 0), true, true);
            }
            left.Freeze();

            // 右侧面：外右下 → 外右上 → 顶右上 → 顶右下（梯形，用深色）
            var right = new StreamGeometry();
            using (var rc = right.Open())
            {
                rc.BeginFigure(new Point(w, h), true, true);
                rc.LineTo(new Point(w, 0), true, true);
                rc.LineTo(new Point(top.Right, top.Top), true, true);
                rc.LineTo(new Point(top.Right, top.Bottom), true, true);
            }
            right.Freeze();

            // 底部立面：顶左下 → 顶右下 → 外右下 → 外左下（梯形）
            var bottom = new StreamGeometry();
            using (var bc = bottom.Open())
            {
                bc.BeginFigure(new Point(top.Left, top.Bottom), true, true);
                bc.LineTo(new Point(top.Right, top.Bottom), true, true);
                bc.LineTo(new Point(w, h), true, true);
                bc.LineTo(new Point(0, h), true, true);
            }
            bottom.Freeze();

            var clip = RoundedRect(outer, r);
            clip.Freeze();

            _leftGeometry = left;
            _rightGeometry = right;
            _bottomGeometry = bottom;
            _clipGeometry = clip;
        }

        private static StreamGeometry RoundedRect(Rect rect, double radius)
        {
            var g = new StreamGeometry();
            double r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2.0);
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(rect.Left + r, rect.Top), true, true);
                c.LineTo(new Point(rect.Right - r, rect.Top), true, true);
                c.ArcTo(new Point(rect.Right, rect.Top + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                c.LineTo(new Point(rect.Right, rect.Bottom - r), true, true);
                c.ArcTo(new Point(rect.Right - r, rect.Bottom), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                c.LineTo(new Point(rect.Left + r, rect.Bottom), true, true);
                c.ArcTo(new Point(rect.Left, rect.Bottom - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                c.LineTo(new Point(rect.Left, rect.Top + r), true, true);
                c.ArcTo(new Point(rect.Left + r, rect.Top), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
            }
            return g;
        }
    }
}
