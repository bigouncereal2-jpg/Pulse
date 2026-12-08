using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Pulse.Controls;

public interface ISeries
{
    int Count { get; }
    double this[int index] { get; }
    /// <summary>Total samples ever added (keeps growing after the buffer wraps).</summary>
    long Total { get; }
}

/// <summary>Fixed-capacity ring buffer used for live charts.</summary>
public sealed class RingBuffer(int capacity) : ISeries
{
    readonly double[] _data = new double[capacity];
    int _start;
    public int Count { get; private set; }
    public long Total { get; private set; }
    public double this[int index] => _data[(_start + index) % _data.Length];
    public double Last => Count == 0 ? 0 : this[Count - 1];

    public void Add(double v)
    {
        Total++;
        if (Count < _data.Length) _data[(_start + Count++) % _data.Length] = v;
        else { _data[_start] = v; _start = (_start + 1) % _data.Length; }
    }

    public double MaxOfLast(int n)
    {
        double m = 0;
        for (var i = Math.Max(0, Count - n); i < Count; i++) m = Math.Max(m, this[i]);
        return m;
    }
}

public sealed class ArraySeries(double[] data) : ISeries
{
    public int Count => data.Length;
    public long Total => data.Length;
    public double this[int index] => data[index];
}

/// <summary>Lightweight area/line chart rendered directly with a DrawingContext.</summary>
public sealed class LineChart : FrameworkElement
{
    static DependencyProperty Reg<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(LineChart), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SeriesProperty = Reg<ISeries?>(nameof(Series), null);
    public static readonly DependencyProperty Series2Property = Reg<ISeries?>(nameof(Series2), null);
    public static readonly DependencyProperty MaximumProperty = Reg(nameof(Maximum), 100.0);
    public static readonly DependencyProperty PointsProperty = Reg(nameof(Points), 0);
    public static readonly DependencyProperty StrokeProperty = Reg<Brush>(nameof(Stroke), Brushes.DodgerBlue);
    public static readonly DependencyProperty ShowGridProperty = Reg(nameof(ShowGrid), true);
    public static readonly DependencyProperty GridColumnsProperty = Reg(nameof(GridColumns), 10);
    public static readonly DependencyProperty GridRowsProperty = Reg(nameof(GridRows), 4);
    public static readonly DependencyProperty StrokeThicknessProperty = Reg(nameof(StrokeThickness), 1.6);
    public static readonly DependencyProperty RevisionProperty = Reg(nameof(Revision), 0L);
    public static readonly DependencyProperty HoverFormatterProperty = Reg<Func<int, string>?>(nameof(HoverFormatter), null);
    public static readonly DependencyProperty FillProperty = Reg(nameof(Fill), true);
    public static readonly DependencyProperty PinnedIndexProperty = Reg(nameof(PinnedIndex), -1);

    public ISeries? Series { get => (ISeries?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public ISeries? Series2 { get => (ISeries?)GetValue(Series2Property); set => SetValue(Series2Property, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public int Points { get => (int)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public bool ShowGrid { get => (bool)GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    public int GridColumns { get => (int)GetValue(GridColumnsProperty); set => SetValue(GridColumnsProperty, value); }
    public int GridRows { get => (int)GetValue(GridRowsProperty); set => SetValue(GridRowsProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public long Revision { get => (long)GetValue(RevisionProperty); set => SetValue(RevisionProperty, value); }
    public Func<int, string>? HoverFormatter { get => (Func<int, string>?)GetValue(HoverFormatterProperty); set => SetValue(HoverFormatterProperty, value); }
    public bool Fill { get => (bool)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public int PinnedIndex { get => (int)GetValue(PinnedIndexProperty); set => SetValue(PinnedIndexProperty, value); }

    /// <summary>Raised with the data index under the mouse (-1 when the mouse leaves).</summary>
    public event EventHandler<int>? HoverIndexChanged;
    /// <summary>Raised with the data index that was clicked.</summary>
    public event EventHandler<int>? PointClicked;
    int _hoverIndex = -1;
    long? _freezeTotal;

    /// <summary>Live charts freeze while the cursor is over them so the hovered point doesn't scroll away.</summary>
    bool Freezable => HoverFormatter != null && Series is RingBuffer;

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        if (Freezable) _freezeTotal = Series!.Total;
    }

    int Lag(ISeries s) => _freezeTotal is long f ? (int)Math.Clamp(s.Total - f, 0, Math.Max(0, s.Count - 2)) : 0;

    Point? _mouse;
    static readonly Dictionary<Color, (Pen grid, Pen border, Brush fill)> Cache = [];

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (HoverFormatter == null) return;
        _mouse = e.GetPosition(this);
        var i = IndexAt(_mouse.Value.X);
        if (i != _hoverIndex) { _hoverIndex = i; HoverIndexChanged?.Invoke(this, i); }
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _mouse = null;
        _freezeTotal = null;
        if (_hoverIndex != -1) { _hoverIndex = -1; HoverIndexChanged?.Invoke(this, -1); }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var i = IndexAt(e.GetPosition(this).X);
        if (i >= 0) PointClicked?.Invoke(this, i);
    }

    int IndexAt(double x)
    {
        if (Series is not { Count: > 0 } s) return -1;
        var (start, count, step) = Layout(s, ActualWidth);
        var j = (int)Math.Round((x - (ActualWidth - (count - 1) * step)) / step);
        return j < 0 || j >= count ? -1 : start + j;
    }

    static (Pen grid, Pen border, Brush fill) Styles(Color c)
    {
        if (Cache.TryGetValue(c, out var s)) return s;
        // Engraved scale: neutral hairlines, so the only color on the glass is the trace itself.
        var grid = new Pen(new SolidColorBrush(Color.FromArgb(14, 237, 237, 237)), 1);
        var border = new Pen(new SolidColorBrush(Color.FromArgb(28, 237, 237, 237)), 1);
        var fill = new LinearGradientBrush(Color.FromArgb(56, c.R, c.G, c.B), Color.FromArgb(4, c.R, c.G, c.B), 90);
        grid.Freeze(); border.Freeze(); fill.Freeze();
        return Cache[c] = (grid, border, fill);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;
        var color = (Stroke as SolidColorBrush)?.Color ?? Colors.DodgerBlue;
        var (gridPen, borderPen, fill) = Styles(color);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        if (ShowGrid)
        {
            for (var i = 1; i < GridColumns; i++)
            {
                var x = Math.Round(w * i / GridColumns) + 0.5;
                dc.DrawLine(gridPen, new Point(x, 0), new Point(x, h));
            }
            for (var i = 1; i < GridRows; i++)
            {
                var y = Math.Round(h * i / GridRows) + 0.5;
                dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
            }
        }

        var max = Maximum <= 0 || double.IsNaN(Maximum) ? 1 : Maximum;
        var pen = new Pen(Stroke, StrokeThickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        if (Series2 != null)
        {
            var dashed = new Pen(Stroke, StrokeThickness) { DashStyle = new DashStyle([3, 2], 0), LineJoin = PenLineJoin.Round };
            dashed.Freeze();
            DrawSeries(dc, Series2, dashed, null, w, h, max);
        }
        DrawSeries(dc, Series, pen, Fill ? fill : null, w, h, max);
        DrawTraceHead(dc, w, h, max);

        if (ShowGrid) dc.DrawRectangle(null, borderPen, new Rect(0.5, 0.5, w - 1, h - 1));
        DrawPinned(dc, w, h, max, color);
        if (_freezeTotal != null)
        {
            var tag = new FormattedText("❚❚ Paused", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Cascadia Mono, Consolas"), 11, new SolidColorBrush(Color.FromRgb(161, 161, 166)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            var box = new Rect(8, h - tag.Height - 16, tag.Width + 16, tag.Height + 8);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(230, 35, 35, 37)), null, box, 4, 4);
            dc.DrawText(tag, new Point(box.X + 8, box.Y + 4));
        }
        DrawHover(dc, w, h, max, color);
    }

    (int start, int count, double step) Layout(ISeries s, double w)
    {
        var n = Math.Max(2, Points > 0 ? Points : s.Count);
        var avail = s.Count - Lag(s);
        var count = Math.Min(avail, n);
        return (avail - count, count, w / (n - 1));
    }

    void DrawSeries(DrawingContext dc, ISeries? s, Pen pen, Brush? fill, double w, double h, double max)
    {
        if (s == null || s.Count == 0) return;
        var (start, count, step) = Layout(s, w);
        var line = new StreamGeometry();
        var area = fill != null ? new StreamGeometry() : null;
        using (var lc = line.Open())
        using (var ac = area?.Open())
        {
            var open = false;
            double lastX = 0;
            for (var j = 0; j < count; j++)
            {
                var v = s[start + j];
                var x = w - (count - 1 - j) * step;
                if (double.IsNaN(v))
                {
                    if (open) ac?.LineTo(new Point(lastX, h), false, false);
                    open = false;
                    continue;
                }
                var y = h - Math.Clamp(v / max, 0, 1) * (h - 2) - 1;
                if (!open)
                {
                    lc.BeginFigure(new Point(x, y), false, false);
                    ac?.BeginFigure(new Point(x, h), true, true);
                    ac?.LineTo(new Point(x, y), false, false);
                    open = true;
                }
                else
                {
                    lc.LineTo(new Point(x, y), true, true);
                    ac?.LineTo(new Point(x, y), false, false);
                }
                lastX = x;
            }
            if (open) ac?.LineTo(new Point(lastX, h), false, false);
        }
        line.Freeze();
        if (area != null) { area.Freeze(); dc.DrawGeometry(fill, null, area); }
        dc.DrawGeometry(null, pen, line);
    }

    /// <summary>Signature: a small beam dot on the newest sample of a live trace.</summary>
    void DrawTraceHead(DrawingContext dc, double w, double h, double max)
    {
        if (_freezeTotal != null || Series is not RingBuffer { Count: > 1 } s) return;
        var v = s[s.Count - 1];
        if (double.IsNaN(v)) return;
        var y = h - Math.Clamp(v / max, 0, 1) * (h - 2) - 1;
        var r = Math.Max(2, StrokeThickness + 0.8);
        dc.DrawEllipse(Stroke, null, new Point(w - r, y), r, r);
    }

    void DrawPinned(DrawingContext dc, double w, double h, double max, Color color)
    {
        if (PinnedIndex < 0 || Series is not { Count: > 0 } s || PinnedIndex >= s.Count) return;
        var (start, count, step) = Layout(s, w);
        var j = PinnedIndex - start;
        if (j < 0 || j >= count) return;
        var x = Math.Round(w - (count - 1 - j) * step) + 0.5;
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)), null, new Rect(x - Math.Max(2, step / 2), 0, Math.Max(4, step), h));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(220, color.R, color.G, color.B)), 1.5), new Point(x, 0), new Point(x, h));
        var v = s[PinnedIndex];
        if (!double.IsNaN(v))
            dc.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(color), 2), new Point(x, h - Math.Clamp(v / max, 0, 1) * (h - 2) - 1), 4, 4);
    }

    void DrawHover(DrawingContext dc, double w, double h, double max, Color color)
    {
        if (_mouse is not { } m || HoverFormatter == null || Series is not { Count: > 0 } s) return;
        var (start, count, step) = Layout(s, w);
        var first = w - (count - 1) * step;
        var j = (int)Math.Round((m.X - first) / step);
        if (j < 0 || j >= count) return;
        var x = first + j * step;
        var guide = new Pen(new SolidColorBrush(Color.FromArgb(90, 237, 237, 237)), 1) { DashStyle = DashStyles.Dot };
        dc.DrawLine(guide, new Point(Math.Round(x) + 0.5, 0), new Point(Math.Round(x) + 0.5, h));
        var v = s[start + j];
        if (!double.IsNaN(v))
        {
            var y = h - Math.Clamp(v / max, 0, 1) * (h - 2) - 1;
            dc.DrawEllipse(new SolidColorBrush(color), new Pen(new SolidColorBrush(Color.FromRgb(20, 20, 21)), 2), new Point(x, y), 4, 4);
        }
        var text = new FormattedText(HoverFormatter(start + j), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Cascadia Mono, Consolas"), 11.5, new SolidColorBrush(Color.FromRgb(237, 237, 237)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var bw = text.Width + 24;
        var bh = text.Height + 16;
        var bx = x + 10 + bw > w ? x - 10 - bw : x + 10;
        var box = new Rect(Math.Max(0, bx), 6, bw, bh);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(240, 35, 35, 37)), new Pen(new SolidColorBrush(Color.FromArgb(36, 237, 237, 237)), 1), box, 8, 8);
        dc.DrawText(text, new Point(box.X + 12, box.Y + 8));
    }
}

/// <summary>Label + big value block.</summary>
public sealed class Stat : Control
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(Stat));
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(Stat));
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
}

/// <summary>Key/value detail row.</summary>
public sealed class Kv : Control
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(nameof(Key), typeof(string), typeof(Kv));
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(Kv));
    public string Key { get => (string)GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
}
