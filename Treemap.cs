using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Charon.Core;

namespace Charon;

/// <summary>Squarified treemap with nested folders, drawn straight into a DrawingContext.</summary>
public sealed class Treemap : FrameworkElement
{
    readonly record struct Cell(Rect R, DNode N, int Depth, bool Label);

    readonly List<Cell> _cells = new();
    DNode? _root, _selected, _hover;

    public Func<DNode, Brush>? ColorOf { get; set; }
    public event Action<DNode?>? HoverChanged;
    public event Action<DNode>? CellClicked;
    public event Action<DNode>? CellDoubleClicked;
    public event Action<DNode>? CellRightClicked;

    const int MaxCells = 70000;
    const double HeaderH = 17;

    static readonly Brush BgBrush = Frozen(Color.FromRgb(0x14, 0x0D, 0x17));
    static readonly Brush[] DirBrushes =
    {
        Frozen(Color.FromRgb(0x1E, 0x14, 0x22)),
        Frozen(Color.FromRgb(0x26, 0x1A, 0x2B)),
        Frozen(Color.FromRgb(0x2E, 0x20, 0x34)),
    };
    static readonly Brush FallbackBrush = Frozen(Color.FromRgb(0x55, 0x48, 0x5E));
    static readonly Brush LabelBrush = Frozen(Color.FromRgb(0xF3, 0xE9, 0xEF));
    static readonly Brush LabelMuted = Frozen(Color.FromRgb(0xA7, 0x95, 0xAC));
    static readonly Brush Shine = MakeShine();
    static readonly Pen SelPen = FrozenPen(Color.FromRgb(0xE8, 0xB6, 0x5C), 2.5);
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Pen FrozenPen(Color c, double w) { var p = new Pen(new SolidColorBrush(c), w); p.Freeze(); return p; }

    static Brush MakeShine()
    {
        // cushion-like light: top-left brighter, bottom-right darker
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), 0),
                new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.45),
                new GradientStop(Color.FromArgb(0x40, 0x00, 0x00, 0x00), 1),
            },
        };
        g.Freeze();
        return g;
    }

    public DNode? Selected
    {
        get => _selected;
        set { _selected = value; InvalidateVisual(); }
    }

    public void SetRoot(DNode? root)
    {
        _root = root;
        _selected = null;
        _hover = null;
        Relayout();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Relayout();
    }

    void Relayout()
    {
        _cells.Clear();
        if (_root != null && ActualWidth > 4 && ActualHeight > 4)
            Layout(_root, new Rect(0, 0, ActualWidth, ActualHeight), 0);
        InvalidateVisual();
    }

    void Layout(DNode dir, Rect r, int depth)
    {
        if (dir.Children == null || _cells.Count > MaxCells) return;
        var items = dir.Children.Where(c => c.Size > 0).ToList();
        if (items.Count == 0) return;

        var rects = Squarify(items, r);
        for (int i = 0; i < items.Count; i++)
        {
            var cr = rects[i];
            if (cr.Width < 1 || cr.Height < 1) continue;
            var node = items[i];
            bool label = node.IsDir && cr.Width > 70 && cr.Height > 42 && depth <= 3;
            _cells.Add(new Cell(cr, node, depth, label));

            if (node.IsDir && cr.Width > 8 && cr.Height > 8 && _cells.Count < MaxCells)
            {
                double top = label ? HeaderH : 2;
                var inner = new Rect(cr.X + 2, cr.Y + top, Math.Max(0, cr.Width - 4), Math.Max(0, cr.Height - top - 2));
                if (inner.Width > 2 && inner.Height > 2) Layout(node, inner, depth + 1);
            }
        }
    }

    static Rect[] Squarify(List<DNode> items, Rect r)
    {
        var res = new Rect[items.Count];
        double total = 0;
        foreach (var it in items) total += it.Size;
        if (total <= 0 || r.Width <= 0 || r.Height <= 0) return res;

        double scale = r.Width * r.Height / total;
        int i = 0;
        var rem = r;
        while (i < items.Count)
        {
            double side = Math.Min(rem.Width, rem.Height);
            if (side <= 0.0001) break;

            double rowMax = items[i].Size * scale, rowSum = 0, worst = double.MaxValue;
            int j = i;
            while (j < items.Count)
            {
                double a = items[j].Size * scale;
                double ns = rowSum + a;
                double w = Math.Max(side * side * rowMax / (ns * ns), ns * ns / (side * side * a));
                if (j > i && w > worst) break;
                worst = w;
                rowSum = ns;
                j++;
            }

            if (rem.Width >= rem.Height)
            {
                double colW = rowSum / rem.Height, y = rem.Y;
                for (int k = i; k < j; k++)
                {
                    double hh = items[k].Size * scale / colW;
                    res[k] = new Rect(rem.X, y, colW, hh);
                    y += hh;
                }
                rem = new Rect(rem.X + colW, rem.Y, Math.Max(0, rem.Width - colW), rem.Height);
            }
            else
            {
                double rowH = rowSum / rem.Width, x = rem.X;
                for (int k = i; k < j; k++)
                {
                    double ww = items[k].Size * scale / rowH;
                    res[k] = new Rect(x, rem.Y, ww, rowH);
                    x += ww;
                }
                rem = new Rect(rem.X, rem.Y + rowH, rem.Width, Math.Max(0, rem.Height - rowH));
            }
            i = j;
        }
        return res;
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(BgBrush, null, new Rect(RenderSize));
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Rect? selRect = null;

        foreach (var c in _cells)
        {
            var r = c.R;
            if (c.N.IsDir)
            {
                dc.DrawRectangle(DirBrushes[Math.Min(c.Depth, DirBrushes.Length - 1)], null, r);
                if (c.Label)
                {
                    var ft = new FormattedText($"{c.N.Name}  {Format.Size(c.N.Size)}", CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, Face, 11, c.Depth == 0 ? LabelBrush : LabelMuted, dip)
                    {
                        MaxTextWidth = Math.Max(1, r.Width - 8),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    dc.DrawText(ft, new Point(r.X + 4, r.Y + 1.5));
                }
            }
            else
            {
                var fr = r.Width > 2 && r.Height > 2 ? new Rect(r.X + 0.5, r.Y + 0.5, r.Width - 1, r.Height - 1) : r;
                dc.DrawRectangle(ColorOf?.Invoke(c.N) ?? FallbackBrush, null, fr);
                if (fr.Width > 6 && fr.Height > 6) dc.DrawRectangle(Shine, null, fr);
            }
            if (c.N == _selected) selRect = r;
        }

        if (selRect is { } s) dc.DrawRectangle(null, SelPen, s);
    }

    DNode? HitTest(Point p)
    {
        for (int i = _cells.Count - 1; i >= 0; i--)
            if (_cells[i].R.Contains(p)) return _cells[i].N;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var n = HitTest(e.GetPosition(this));
        if (n == _hover) return;
        _hover = n;
        HoverChanged?.Invoke(n);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        HoverChanged?.Invoke(null);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (HitTest(e.GetPosition(this)) is not { } n) return;
        if (e.ClickCount >= 2) CellDoubleClicked?.Invoke(n);
        else CellClicked?.Invoke(n);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (HitTest(e.GetPosition(this)) is { } n) CellRightClicked?.Invoke(n);
        e.Handled = true;
    }
}
