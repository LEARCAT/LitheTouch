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
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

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
        new FrameworkPropertyMetadata(2.2, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxThicknessProperty = DependencyProperty.Register(
        nameof(MaxThickness),
        typeof(double),
        typeof(StrokeCanvas),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly List<InkPoint> _currentPoints = new();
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
            var dash = new DashStyle(new double[] { 4, 4 }, 0);
            var crossPen = new Pen(GuideLineBrush, 1) { DashStyle = dash };
            crossPen.Freeze();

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
                var diagonalPen = new Pen(GuideLineBrush, 1) { DashStyle = dash };
                diagonalPen.Freeze();

                drawingContext.PushOpacity(0.5);
                drawingContext.DrawLine(diagonalPen, new Point(8, 8), new Point(ActualWidth - 8, ActualHeight - 8));
                drawingContext.DrawLine(diagonalPen, new Point(ActualWidth - 8, 8), new Point(8, ActualHeight - 8));
                drawingContext.Pop();
            }
        }

        if (Strokes is not null)
        {
            foreach (var stroke in Strokes)
            {
                DrawStroke(drawingContext, stroke.Points);
            }
        }

        if (_currentPoints.Count > 0)
        {
            DrawStroke(drawingContext, _currentPoints);
        }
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

        for (var i = 1; i < points.Count; i++)
        {
            var from = points[i - 1];
            var to = points[i];
            var pressure = (from.Pressure + to.Pressure) / 2;
            // 压感只作为粗细调制，缺省 0.5 时接近基础粗细。
            var thickness = baseThickness + ((maxThickness - baseThickness) * NmCompat.Clamp(pressure, 0f, 1f));

            var pen = new Pen(brush, Math.Max(0.5, thickness))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };
            pen.Freeze();

            drawingContext.DrawLine(pen, new Point(from.X, from.Y), new Point(to.X, to.Y));
        }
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
        AppendPoint(e.GetPosition(this), 0.5f, NmCompat.TickCount64);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_drawing || e.StylusDevice is not null)
        {
            return;
        }

        AppendPoint(e.GetPosition(this), 0.5f, NmCompat.TickCount64);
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
        foreach (var point in stylusPoints)
        {
            var pressure = point.PressureFactor;
            if (pressure <= 0)
            {
                pressure = 0.5f;
            }

            AppendPoint(new Point(point.X, point.Y), pressure, NmCompat.TickCount64);
        }
    }

    private void AppendPoint(Point position, float pressure, long timestamp)
    {
        var point = new InkPoint((float)position.X, (float)position.Y, pressure, timestamp);

        // 去掉过近点（采样抽稀到 1.5 DIP）：减少数据量，也让识别输入更干净。
        if (!StrokeProcessor.ShouldAppendSample(_currentPoints, point))
        {
            return;
        }

        _currentPoints.Add(point);
        InvalidateVisual();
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

        if (e.NewValue is INotifyCollectionChanged collection)
        {
            canvas._observedCollection = collection;
            collection.CollectionChanged += canvas.OnCollectionChanged;
        }

        canvas.InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        InvalidateVisual();
    }
}
