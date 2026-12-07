using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Flow.Model;

namespace Flow.Controls;

/// <summary>Draws a diagram in world coordinates. Shared by the on-screen view and PNG export.</summary>
public static class DiagramRenderer
{
    public const double NodeFontSize = 14;
    public const double LabelFontSize = 12;
    public const double ArrowLength = 11;
    public const double ArrowHalfWidth = 5.5;

    public static readonly Color AccentColor = Color.Parse("#2F80ED");
    public static readonly IBrush AccentBrush = new SolidColorBrush(AccentColor);
    public static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#1F2328"));
    private static readonly IBrush StrokeBrush = new SolidColorBrush(Color.Parse("#3D4450"));
    private static readonly IBrush EdgeBrush = new SolidColorBrush(Color.Parse("#4A5260"));
    private static readonly IBrush LabelBackground = new SolidColorBrush(Colors.White);
    private static readonly IPen NodePen = new Pen(StrokeBrush, 1.5);
    private static readonly IPen EdgePen = new Pen(EdgeBrush, 1.5, lineJoin: PenLineJoin.Round);
    private static readonly IPen EdgeSelectedPen = new Pen(AccentBrush, 2.5, lineJoin: PenLineJoin.Round);
    private static readonly IPen LabelPen = new Pen(new SolidColorBrush(Color.Parse("#C9CED6")), 1);
    private static readonly Typeface Face = new(FontFamily.Default);
    private static readonly Dictionary<string, IBrush> FillCache = new(StringComparer.OrdinalIgnoreCase);

    public static IBrush FillBrush(string hex)
    {
        if (!FillCache.TryGetValue(hex, out var brush))
        {
            brush = Color.TryParse(hex, out var c) ? new SolidColorBrush(c) : Brushes.White;
            FillCache[hex] = brush;
        }
        return brush;
    }

    public static void Draw(DrawingContext ctx, Diagram d, Edge? selectedEdge = null)
    {
        foreach (var e in d.Edges)
            DrawEdge(ctx, d, e, ReferenceEquals(e, selectedEdge));
        foreach (var n in d.Nodes)
            DrawNode(ctx, n);
    }

    public static void DrawNode(DrawingContext ctx, Node n)
    {
        DrawNodeShape(ctx, n, FillBrush(n.Fill), NodePen);
        DrawNodeText(ctx, n);
    }

    public static void DrawNodeShape(DrawingContext ctx, Node n, IBrush? fill, IPen pen)
    {
        var r = n.Bounds;
        switch (n.Shape)
        {
            case NodeShape.Rounded:
                var radius = Math.Min(r.Width, r.Height) / 2;
                ctx.DrawRectangle(fill, pen, r, radius, radius);
                break;
            case NodeShape.Decision:
                ctx.DrawGeometry(fill, pen, Polygon(
                    new Point(r.Center.X, r.Top), new Point(r.Right, r.Center.Y),
                    new Point(r.Center.X, r.Bottom), new Point(r.Left, r.Center.Y)));
                break;
            case NodeShape.Ellipse:
                ctx.DrawEllipse(fill, pen, r.Center, r.Width / 2, r.Height / 2);
                break;
            default:
                ctx.DrawRectangle(fill, pen, r, 4, 4);
                break;
        }
    }

    /// <summary>The area inside a node available for its text.</summary>
    public static Rect TextArea(Node n)
    {
        var r = n.Bounds;
        double fx = n.Shape switch { NodeShape.Decision => 0.62, NodeShape.Ellipse => 0.74, _ => 1 };
        double fy = n.Shape switch { NodeShape.Decision => 0.62, NodeShape.Ellipse => 0.74, _ => 1 };
        double w = Math.Max(10, r.Width * fx - 12);
        double h = Math.Max(10, r.Height * fy - 6);
        return new Rect(r.Center.X - w / 2, r.Center.Y - h / 2, w, h);
    }

    private static void DrawNodeText(DrawingContext ctx, Node n)
    {
        if (string.IsNullOrEmpty(n.Text)) return;
        var area = TextArea(n);
        var ft = MakeText(n.Text, NodeFontSize);
        ft.MaxTextWidth = area.Width;
        ft.MaxTextHeight = area.Height;
        ft.TextAlignment = TextAlignment.Center;
        ft.Trimming = TextTrimming.CharacterEllipsis;
        ctx.DrawText(ft, new Point(area.X, n.Center.Y - ft.Height / 2));
    }

    public static void DrawEdge(DrawingContext ctx, Diagram d, Edge e, bool selected)
    {
        var pts = Geo.EdgePoints(d, e);
        if (pts is null) return;
        DrawArrow(ctx, pts, selected ? EdgeSelectedPen : EdgePen, selected ? AccentBrush : EdgeBrush);
        if (!string.IsNullOrWhiteSpace(e.Label))
            DrawLabel(ctx, e.Label, Geo.Midpoint(pts), selected);
    }

    /// <summary>Draws a polyline that ends in a filled arrowhead.</summary>
    public static void DrawArrow(DrawingContext ctx, IReadOnlyList<Point> pts, IPen pen, IBrush headBrush)
    {
        if (pts.Count < 2) return;
        var tip = pts[^1];
        var dir = Geo.Normalize(tip - pts[^2]);
        var basePt = tip - dir * ArrowLength;

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(pts[0], false);
            for (int i = 1; i < pts.Count - 1; i++) g.LineTo(pts[i]);
            g.LineTo(basePt);
            g.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, geo);

        var perp = new Vector(-dir.Y, dir.X) * ArrowHalfWidth;
        ctx.DrawGeometry(headBrush, null, Polygon(tip, basePt + perp, basePt - perp));
    }

    public static Rect LabelRect(string label, Point center)
    {
        var ft = MakeText(label, LabelFontSize);
        return new Rect(center.X - ft.Width / 2 - 5, center.Y - ft.Height / 2 - 2, ft.Width + 10, ft.Height + 4);
    }

    private static void DrawLabel(DrawingContext ctx, string label, Point center, bool selected)
    {
        var ft = MakeText(label, LabelFontSize);
        var rect = new Rect(center.X - ft.Width / 2 - 5, center.Y - ft.Height / 2 - 2, ft.Width + 10, ft.Height + 4);
        ctx.DrawRectangle(LabelBackground, selected ? EdgeSelectedPen : LabelPen, rect, 3, 3);
        ctx.DrawText(ft, new Point(rect.X + 5, rect.Y + 2));
    }

    public static FormattedText MakeText(string text, double size) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, TextBrush);

    public static StreamGeometry Polygon(params Point[] pts)
    {
        var geo = new StreamGeometry();
        using var g = geo.Open();
        g.BeginFigure(pts[0], true);
        for (int i = 1; i < pts.Length; i++) g.LineTo(pts[i]);
        g.EndFigure(true);
        return geo;
    }
}
