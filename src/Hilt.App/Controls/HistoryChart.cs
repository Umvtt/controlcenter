using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Hilt.App.Controls;

/// <summary>The last three minutes of temperatures. A null is a moment without a reading and shows as a gap.</summary>
public sealed class SensorHistory
{
    public const int Capacity = 90;
    private readonly List<(int? Cpu, int? Gpu)> _points = [];

    public IReadOnlyList<(int? Cpu, int? Gpu)> Points => _points;
    public event Action? Changed;

    public void Add(int? cpu, int? gpu)
    {
        _points.Add((cpu, gpu));
        if (_points.Count > Capacity) _points.RemoveAt(0);
        Changed?.Invoke();
    }

    public void Clear() { _points.Clear(); Changed?.Invoke(); }
}

public sealed class HistoryChart : Control
{
    private const double Low = 30, High = 100, SecondsPerPoint = 2;
    private const double LabelWidth = 38, LabelHeight = 22, Top = 8, Right = 10;

    public static readonly StyledProperty<SensorHistory?> HistoryProperty = AvaloniaProperty.Register<HistoryChart, SensorHistory?>(nameof(History));
    public static readonly StyledProperty<IBrush?> CpuBrushProperty = AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(CpuBrush));
    public static readonly StyledProperty<IBrush?> GpuBrushProperty = AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(GpuBrush));
    public static readonly StyledProperty<IBrush?> LineBrushProperty = AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(LineBrush));
    public static readonly StyledProperty<IBrush?> LabelBrushProperty = AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(LabelBrush));
    public static readonly StyledProperty<IBrush?> InkBrushProperty = AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(InkBrush));
    public static readonly StyledProperty<IBrush?> SurfaceBrushProperty = AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(SurfaceBrush));

    public SensorHistory? History { get => GetValue(HistoryProperty); set => SetValue(HistoryProperty, value); }
    public IBrush? CpuBrush { get => GetValue(CpuBrushProperty); set => SetValue(CpuBrushProperty, value); }
    public IBrush? GpuBrush { get => GetValue(GpuBrushProperty); set => SetValue(GpuBrushProperty, value); }
    public IBrush? LineBrush { get => GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public IBrush? LabelBrush { get => GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public IBrush? InkBrush { get => GetValue(InkBrushProperty); set => SetValue(InkBrushProperty, value); }
    public IBrush? SurfaceBrush { get => GetValue(SurfaceBrushProperty); set => SetValue(SurfaceBrushProperty, value); }

    private double? _pointerX;

    static HistoryChart() => AffectsRender<HistoryChart>(HistoryProperty, CpuBrushProperty, GpuBrushProperty, LineBrushProperty, LabelBrushProperty, InkBrushProperty, SurfaceBrushProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != HistoryProperty) return;
        if (change.OldValue is SensorHistory old) old.Changed -= InvalidateVisual;
        if (change.NewValue is SensorHistory current && TopLevel.GetTopLevel(this) is not null) current.Changed += InvalidateVisual;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (History is not { } history) return;
        history.Changed -= InvalidateVisual;
        history.Changed += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (History is { } history) history.Changed -= InvalidateVisual;
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _pointerX = e.GetPosition(this).X; InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointerX = null; InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        var plot = new Rect(LabelWidth, Top, Math.Max(0, Bounds.Width - LabelWidth - Right), Math.Max(0, Bounds.Height - Top - LabelHeight));
        if (plot.Width <= 0 || plot.Height <= 0) return;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // Makes the whole area react to the pointer.

        var grid = new Pen(LineBrush, 1);
        foreach (var degrees in new[] { 40, 60, 80, 100 })
        {
            var y = Math.Round(Y(degrees)) + 0.5;
            context.DrawLine(grid, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text($"{degrees}°", LabelBrush);
            context.DrawText(label, new Point(plot.Left - 8 - label.Width, y - label.Height / 2));
        }
        context.DrawText(Text("3 min ago", LabelBrush), new Point(plot.Left, plot.Bottom + 5));
        var now = Text("Now", LabelBrush);
        context.DrawText(now, new Point(plot.Right - now.Width, plot.Bottom + 5));

        var points = History?.Points ?? [];
        if (points.Count == 0) return;
        Series(points.Select(p => p.Gpu).ToArray(), GpuBrush);
        Series(points.Select(p => p.Cpu).ToArray(), CpuBrush);
        if (_pointerX is { } pointer) Tooltip(pointer);

        double X(int index) => plot.Right - (points.Count - 1 - index) * plot.Width / (SensorHistory.Capacity - 1);
        double Y(double value) => plot.Bottom - (Math.Clamp(value, Low, High) - Low) / (High - Low) * plot.Height;

        void Series(int?[] values, IBrush? brush)
        {
            var pen = new Pen(brush, 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                var open = false;
                for (var i = 0; i < values.Length; i++)
                {
                    if (values[i] is not { } value) { if (open) path.EndFigure(false); open = false; continue; }
                    if (open) path.LineTo(new Point(X(i), Y(value)));
                    else path.BeginFigure(new Point(X(i), Y(value)), false);
                    open = true;
                }
                if (open) path.EndFigure(false);
            }
            context.DrawGeometry(null, pen, geometry);
            if (values[^1] is { } last) Dot(new Point(X(values.Length - 1), Y(last)), brush);
        }

        void Dot(Point center, IBrush? brush)
        {
            context.DrawEllipse(SurfaceBrush, null, center, 6, 6);
            context.DrawEllipse(brush, null, center, 4, 4);
        }

        void Tooltip(double x)
        {
            var index = (int)Math.Round(points.Count - 1 - (plot.Right - x) / plot.Width * (SensorHistory.Capacity - 1));
            index = Math.Clamp(index, 0, points.Count - 1);
            var (cpu, gpu) = points[index];
            var at = X(index);
            context.DrawLine(new Pen(LabelBrush, 1), new Point(at, plot.Top), new Point(at, plot.Bottom));
            if (gpu is { } g) Dot(new Point(at, Y(g)), GpuBrush);
            if (cpu is { } c) Dot(new Point(at, Y(c)), CpuBrush);

            var ago = (points.Count - 1 - index) * SecondsPerPoint;
            var lines = new[]
            {
                (Text(ago == 0 ? "Now" : ago < 60 ? $"{ago:0} s ago" : $"{(int)ago / 60} min {ago % 60:0} s ago", LabelBrush), (IBrush?)null),
                (Text(cpu is null ? "CPU –" : $"CPU {cpu} °C", InkBrush), CpuBrush),
                (Text(gpu is null ? "GPU –" : $"GPU {gpu} °C", InkBrush), GpuBrush),
            };
            var width = lines.Max(l => l.Item1.Width + (l.Item2 is null ? 0 : 16)) + 24;
            var height = lines.Sum(l => l.Item1.Height + 2) + 16;
            var left = at + 12 + width > Bounds.Width ? at - 12 - width : at + 12;
            context.DrawRectangle(SurfaceBrush, new Pen(LineBrush, 1), new RoundedRect(new Rect(left, plot.Top, width, height), 6));
            var y = plot.Top + 8;
            foreach (var (text, key) in lines)
            {
                var indent = 0;
                if (key is not null)
                {
                    context.DrawRectangle(key, null, new RoundedRect(new Rect(left + 12, y + text.Height / 2 - 1.5, 10, 3), 1.5));
                    indent = 16;
                }
                context.DrawText(text, new Point(left + 12 + indent, y));
                y += text.Height + 2;
            }
        }
    }

    private FormattedText Text(string text, IBrush? brush) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(TextElementFont()), 12, brush);

    private FontFamily TextElementFont() => GetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty);
}
