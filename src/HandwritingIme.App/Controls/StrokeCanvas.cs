using System.Collections.Specialized;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using HandwritingIme.Core.Models;
using HandwritingIme.Core.Services;

namespace HandwritingIme.App.Controls;

/// <summary>
/// 手写绘制控件：同时支持鼠标、触控笔（含压感）和触摸。
/// 只负责采集 + 渲染，笔迹模型交给 ViewModel（Core.Models.InkStroke），便于单元测试与替换识别后端。
/// </summary>
public sealed class StrokeCanvas : FrameworkElement
{
    public static readonly DependencyProperty StrokesProperty = DependencyProperty.Register(
        nameof(Strokes),
        typeof(IEnumerable<InkStroke>),
        typeof(StrokeCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnStrokesChanged));

    public static readonly DependencyProperty InkBrushProperty = DependencyProperty.Register(
        nameof(InkBrush),
        typeof(Brush),
        typeof(StrokeCanvas),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender, OnInkStyleChanged));

    public static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush),
        typeof(Brush),
        typeof(StrokeCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GuideLineBrushProperty = DependencyProperty.Register(
        nameof(GuideLineBrush),
        typeof(Brush),
        typeof(StrokeCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaseThicknessProperty = DependencyProperty.Register(
        nameof(BaseThickness),
        typeof(double),
        typeof(StrokeCanvas),
        new FrameworkPropertyMetadata(2.2, FrameworkPropertyMetadataOptions.AffectsRender, OnInkStyleChanged));

    public static readonly DependencyProperty MaxThicknessProperty = DependencyProperty.Register(
        nameof(MaxThickness),
        typeof(double),
        typeof(StrokeCanvas),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsRender, OnInkStyleChanged));

    private static readonly DashStyle GuideDashStyle = CreateGuideDashStyle();
    private readonly List<InkPoint> _currentPoints = new();
    // 笔迹粗细按 0.25px 量化后缓存冻结 Pen：触摸采样率高时避免每个点都 new Pen + Freeze，
    // 显著减少高频书写时的对象分配与 GC 抖动。按画刷引用分组，主题切换时自动失效。
    private readonly Dictionary<int, Pen> _penCache = new();
    private Brush? _penCacheBrush;
    // 已完成笔画的渲染结果缓存：每帧重画当前笔迹时不再逐段重放前面所有笔画；
    // 集合变化或笔刷/粗细变化时作废重建。
    private DrawingGroup? _committedDrawing;
    // 米字格参考线的 DashStyle / Pen 缓存：手写时每一帧 OnRender 都复用，避免逐帧 new Pen + Freeze。
    private Brush? _guidePenBrush;
    private Pen? _guideCrossPen;
    private Pen? _guideDiagonalPen;
    private bool _drawing;
    private int _nextStrokeId = 1;
    private INotifyCollectionChanged? _observedCollection;

    public StrokeCanvas()
    {
        // 需要一个非 null 背景才容易命中测试；具体背景在 OnRender 中绘制。
        IsHitTestVisible = true;
        Focusable = false;
        ClipToBounds = true;
    }

    /// <summary>一笔采集完成（鼠标/笔抬起）。</summary>
    public event EventHandler<InkStroke>? StrokeCollected;

    public IEnumerable<InkStroke>? Strokes
    {
        get => (IEnumerable<InkStroke>?)GetValue(StrokesProperty);
        set => SetValue(StrokesProperty, value);
    }

    public Brush? InkBrush
    {
        get => (Brush?)GetValue(InkBrushProperty);
        set => SetValue(InkBrushProperty, value);
    }

    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    public Brush? GuideLineBrush
    {
        get => (Brush?)GetValue(GuideLineBrushProperty);
        set => SetValue(GuideLineBrushProperty, value);
    }

    public double BaseThickness
    {
        get => (double)GetValue(BaseThicknessProperty);
        set => SetValue(BaseThicknessProperty, value);
    }

    public double MaxThickness
    {
        get => (double)GetValue(MaxThicknessProperty);
        set => SetValue(MaxThicknessProperty, value);
    }

    public bool IsDrawing => _drawing || _currentPoints.Count > 0;

    /// <summary>丢弃正在书写的一笔（例如面板被隐藏时）。</summary>
    public void CancelCurrentStroke()
    {
        _drawing = false;
        _currentPoints.Clear();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);

        if (SurfaceBrush is not null)
        {
            drawingContext.DrawRoundedRectangle(SurfaceBrush, null, bounds, 6, 6);
        }

        // 参考图的手写区有十字 + 对角辅助线：帮助判断字的中心与大小，不参与识别。
        if (GuideLineBrush is not null && ActualHeight > 40)
        {
            if (!ReferenceEquals(_guidePenBrush, GuideLineBrush) || _guideCrossPen is null || _guideDiagonalPen is null)
            {
                _guidePenBrush = GuideLineBrush;
                _guideCrossPen = new Pen(GuideLineBrush, 1) { DashStyle = GuideDashStyle };
                _guideCrossPen.Freeze();
                _guideDiagonalPen = new Pen(GuideLineBrush, 1) { DashStyle = GuideDashStyle };
                _guideDiagonalPen.Freeze();
            }

            var crossPen = _guideCrossPen;
            var centerY = Math.Round(ActualHeight / 2) + 0.5;
            var centerX = Math.Round(ActualWidth / 2) + 0.5;
            // 参考图是米字格：水平中线 + 竖直中线 + 两条对角虚线。
            drawingContext.DrawLine(
                crossPen,
                new Point(12, centerY),
                new Point(Math.Max(12, ActualWidth - 12), centerY));
            drawingContext.DrawLine(
                crossPen,
                new Point(centerX, 12),
                new Point(centerX, Math.Max(12, ActualHeight - 12)));

            if (ActualWidth > 120 && ActualHeight > 120)
            {
                drawingContext.PushOpacity(0.5);
                drawingContext.DrawLine(_guideDiagonalPen, new Point(8, 8), new Point(ActualWidth - 8, ActualHeight - 8));
                drawingContext.DrawLine(_guideDiagonalPen, new Point(ActualWidth - 8, 8), new Point(8, ActualHeight - 8));
                drawingContext.Pop();
            }
        }

        if (Strokes is not null)
        {
            // 只有能收到集合变化通知时才缓存已完成笔画；静态集合每次直接绘制，避免缓存过期。
            if (_observedCollection is not null)
            {
                var committed = _committedDrawing;
                if (committed is null)
                {
                    committed = BuildCommittedDrawing();
                }

                if (committed is not null)
                {
                    drawingContext.DrawDrawing(committed);
                }
            }
            else
            {
                foreach (var stroke in Strokes)
                {
                    DrawStroke(drawingContext, stroke.Points);
                }
            }
        }

        if (_currentPoints.Count > 0)
        {
            DrawStroke(drawingContext, _currentPoints);
        }
    }

    private DrawingGroup? BuildCommittedDrawing()
    {
        if (Strokes is null)
        {
            return null;
        }

        var group = new DrawingGroup();
        using (var context = group.Open())
        {
            foreach (var stroke in Strokes)
            {
                DrawStroke(context, stroke.Points);
            }
        }

        if (group.CanFreeze)
        {
            group.Freeze();
        }

        _committedDrawing = group;
        return group;
    }

    private static DashStyle CreateGuideDashStyle()
    {
        var style = new DashStyle(new double[] { 4, 4 }, 0);
        style.Freeze();
        return style;
    }

    private static void OnInkStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((StrokeCanvas)d)._committedDrawing = null;
    }

    private void DrawStroke(DrawingContext drawingContext, IReadOnlyList<InkPoint> points)
    {
        if (points.Count == 0)
        {
            return;
        }

        var brush = InkBrush ?? Brushes.Black;
        var baseThickness = Math.Max(0.5, BaseThickness);
        var maxThickness = Math.Max(baseThickness, MaxThickness);

        if (points.Count == 1)
        {
            var radius = baseThickness / 2;
            drawingContext.DrawEllipse(brush, null, new Point(points[0].X, points[0].Y), radius, radius);
            return;
        }

        // 画刷变化时清空 Pen 缓存（主题切换 / 动态资源更新）。
        if (!ReferenceEquals(_penCacheBrush, brush))
        {
            _penCache.Clear();
            _penCacheBrush = brush;
        }

        for (var i = 1; i < points.Count; i++)
        {
            var from = points[i - 1];
            var to = points[i];
            var pressure = (from.Pressure + to.Pressure) / 2;
            // 压感只作为粗细调制，缺省 0.5 时接近基础粗细。
            var thickness = baseThickness + ((maxThickness - baseThickness) * NmCompat.Clamp(pressure, 0f, 1f));
            var pen = GetPen(brush, thickness);

            drawingContext.DrawLine(pen, new Point(from.X, from.Y), new Point(to.X, to.Y));
        }
    }

    /// <summary>取量化厚度的冻结 Pen；同厚度段复用同一实例，避免逐点分配。</summary>
    private Pen GetPen(Brush brush, double thickness)
    {
        var thicknessKey = (int)Math.Round(Math.Max(0.5, thickness) * 4); // 0.25px 量化
        if (_penCache.TryGetValue(thicknessKey, out var cached))
        {
            return cached;
        }

        var pen = new Pen(brush, thicknessKey / 4.0)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        _penCache[thicknessKey] = pen;
        return pen;
    }

    protected override void OnStylusDown(StylusDownEventArgs e)
    {
        base.OnStylusDown(e);
        CaptureStylus();

        var points = e.GetStylusPoints(this);
        BeginStroke();
        AppendStylusPoints(points);
        e.Handled = true;
    }

    protected override void OnStylusMove(StylusEventArgs e)
    {
        base.OnStylusMove(e);
        if (!_drawing)
        {
            return;
        }

        AppendStylusPoints(e.GetStylusPoints(this));
        e.Handled = true;
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        base.OnStylusUp(e);
        if (!_drawing)
        {
            return;
        }

        AppendStylusPoints(e.GetStylusPoints(this));
        EndStroke();
        ReleaseStylusCapture();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        // 触摸/笔会被提升为鼠标事件，这里跳过，避免一笔画两遍。
        if (e.StylusDevice is not null)
        {
            return;
        }

        base.OnMouseLeftButtonDown(e);
        CaptureMouse();
        BeginStroke();
        if (AppendPoint(e.GetPosition(this), 0.5f, NmCompat.TickCount64))
        {
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_drawing || e.StylusDevice is not null)
        {
            return;
        }

        if (AppendPoint(e.GetPosition(this), 0.5f, NmCompat.TickCount64))
        {
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (e.StylusDevice is not null || !_drawing)
        {
            return;
        }

        base.OnMouseLeftButtonUp(e);
        AppendPoint(e.GetPosition(this), 0.5f, NmCompat.TickCount64);
        EndStroke();
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drawing && e.StylusDevice is null)
        {
            EndStroke();
        }
    }

    private void BeginStroke()
    {
        _drawing = true;
        _currentPoints.Clear();
    }

    private void AppendStylusPoints(StylusPointCollection stylusPoints)
    {
        var appended = false;
        foreach (var point in stylusPoints)
        {
            var pressure = point.PressureFactor;
            if (pressure <= 0)
            {
                pressure = 0.5f;
            }

            appended |= AppendPoint(new Point(point.X, point.Y), pressure, NmCompat.TickCount64);
        }

        // 一批采样点只重绘一次：触摸高采样率下避免每个点都触发一次完整布局/渲染。
        if (appended)
        {
            InvalidateVisual();
        }
    }

    private bool AppendPoint(Point position, float pressure, long timestamp)
    {
        var point = new InkPoint((float)position.X, (float)position.Y, pressure, timestamp);

        // 去掉过近点（采样抽稀到 1.5 DIP）：减少数据量，也让识别输入更干净。
        if (!StrokeProcessor.ShouldAppendSample(_currentPoints, point))
        {
            return false;
        }

        _currentPoints.Add(point);
        return true;
    }

    private void EndStroke()
    {
        _drawing = false;

        if (_currentPoints.Count == 0)
        {
            return;
        }

        var stroke = new InkStroke(_nextStrokeId++, _currentPoints);
        _currentPoints.Clear();
        InvalidateVisual();

        if (!stroke.IsEmpty)
        {
            StrokeCollected?.Invoke(this, stroke);
        }
    }

    private static void OnStrokesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var canvas = (StrokeCanvas)d;

        if (canvas._observedCollection is not null)
        {
            canvas._observedCollection.CollectionChanged -= canvas.OnCollectionChanged;
            canvas._observedCollection = null;
        }

        canvas._committedDrawing = null;
        if (e.NewValue is INotifyCollectionChanged collection)
        {
            canvas._observedCollection = collection;
            collection.CollectionChanged += canvas.OnCollectionChanged;
        }

        canvas.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _committedDrawing = null;
        InvalidateVisual();
    }
}
