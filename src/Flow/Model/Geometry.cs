using Avalonia;

namespace Flow.Model;

/// <summary>Pure geometry used for edge routing and hit testing (world coordinates).</summary>
public static class Geo
{
    public const double PARALLEL_EDGE_SPACING = 16;

    public static double Length(Vector v) => Math.Sqrt(v.X * v.X + v.Y * v.Y);

    public static Vector Normalize(Vector v)
    {
        double len = Length(v);
        return len < 1e-9 ? new Vector(0, 0) : v / len;
    }

    /// <summary>Point where a ray from the node's center in direction <paramref name="dir"/> leaves its shape.</summary>
    public static Point Boundary(Node n, Vector dir)
    {
        Point c = n.Center;
        double a = n.Width / 2, b = n.Height / 2;
        double dx = Math.Abs(dir.X), dy = Math.Abs(dir.Y);
        if (dx < 1e-9 && dy < 1e-9) return c;

        double t = n.Shape switch
        {
            NodeShape.Decision => 1.0 / (dx / a + dy / b),
            NodeShape.Ellipse => 1.0 / Math.Sqrt(dx * dx / (a * a) + dy * dy / (b * b)),
            NodeShape.Rounded => RoundedRectT(a, b, dx, dy),
            _ => Math.Min(dx < 1e-9 ? double.MaxValue : a / dx, dy < 1e-9 ? double.MaxValue : b / dy),
        };
        return c + dir * t;
    }

    // Pill shape: a rectangle whose short sides are semicircles.
    private static double RoundedRectT(double a, double b, double dx, double dy)
    {
        double r = Math.Min(a, b);
        double tRect = Math.Min(dx < 1e-9 ? double.MaxValue : a / dx, dy < 1e-9 ? double.MaxValue : b / dy);
        double hx = dx * tRect, hy = dy * tRect;
        // Hit lies on a flat part?
        if (a >= b ? hx <= a - r : hy <= b - r) return tRect;
        // Otherwise intersect with the end circle (center offset along the long axis).
        double cx = a >= b ? a - r : 0, cy = a >= b ? 0 : b - r;
        // Solve |t*d - c|^2 = r^2
        double A = dx * dx + dy * dy;
        double B = -2 * (dx * cx + dy * cy);
        double C = cx * cx + cy * cy - r * r;
        double disc = B * B - 4 * A * C;
        if (disc < 0) return tRect;
        return (-B + Math.Sqrt(disc)) / (2 * A);
    }

    /// <summary>Computes the polyline an edge is drawn along, or null if a node is missing.</summary>
    public static List<Point>? EdgePoints(Diagram d, Edge e)
    {
        Node? from = d.FindNode(e.From);
        Node? to = d.FindNode(e.To);
        if (from is null || to is null) return null;

        if (e.Style == EdgeStyle.Elbow)
        {
            List<Point>? elbow = ElbowRoute(from, to);
            if (elbow is not null) return elbow;
        }

        Point ca = from.Center;
        Point cb = to.Center;
        Point p1 = Boundary(from, cb - ca);
        Point p2 = Boundary(to, ca - cb);

        // Spread out edges that join the same pair of nodes so they don't overlap.
        int count = 0, index = 0;
        foreach (Edge other in d.Edges)
        {
            if (other.Style != EdgeStyle.Straight) continue;
            if ((other.From == e.From && other.To == e.To) || (other.From == e.To && other.To == e.From))
            {
                if (ReferenceEquals(other, e)) index = count;
                count++;
            }
        }
        if (count > 1)
        {
            Vector canonical = e.From.CompareTo(e.To) < 0 ? cb - ca : ca - cb;
            Vector dir = Normalize(canonical);
            Vector normal = new Vector(-dir.Y, dir.X);
            Vector offset = normal * ((index - (count - 1) / 2.0) * PARALLEL_EDGE_SPACING);
            p1 += offset;
            p2 += offset;
        }
        return [p1, p2];
    }

    /// <summary>Orthogonal "Z" route between the facing sides of two nodes.</summary>
    private static List<Point>? ElbowRoute(Node from, Node to)
    {
        Rect a = from.Bounds;
        Rect b = to.Bounds;
        Point ca = from.Center;
        Point cb = to.Center;
        double dx = cb.X - ca.X, dy = cb.Y - ca.Y;

        bool hGap = b.Left > a.Right || b.Right < a.Left;
        bool vGap = b.Top > a.Bottom || b.Bottom < a.Top;
        bool horizontal = hGap && (!vGap || Math.Abs(dx) >= Math.Abs(dy));

        if (horizontal)
        {
            Point p1 = new Point(dx > 0 ? a.Right : a.Left, ca.Y);
            Point p2 = new Point(dx > 0 ? b.Left : b.Right, cb.Y);
            if (Math.Abs(p1.Y - p2.Y) < 0.5) return [p1, p2];
            double midX = (p1.X + p2.X) / 2;
            return [p1, new Point(midX, p1.Y), new Point(midX, p2.Y), p2];
        }
        if (vGap)
        {
            Point p1 = new Point(ca.X, dy > 0 ? a.Bottom : a.Top);
            Point p2 = new Point(cb.X, dy > 0 ? b.Top : b.Bottom);
            if (Math.Abs(p1.X - p2.X) < 0.5) return [p1, p2];
            double midY = (p1.Y + p2.Y) / 2;
            return [p1, new Point(p1.X, midY), new Point(p2.X, midY), p2];
        }
        return null; // Nodes overlap: fall back to a straight line.
    }

    /// <summary>The point halfway along a polyline, measured by length.</summary>
    public static Point Midpoint(IReadOnlyList<Point> pts)
    {
        double total = 0;
        for (int i = 1; i < pts.Count; i++) total += Length(pts[i] - pts[i - 1]);
        double half = total / 2;
        for (int i = 1; i < pts.Count; i++)
        {
            double seg = Length(pts[i] - pts[i - 1]);
            if (half <= seg && seg > 0)
                return pts[i - 1] + (pts[i] - pts[i - 1]) * (half / seg);
            half -= seg;
        }
        return pts[^1];
    }

    public static double DistanceToSegment(Point p, Point a, Point b)
    {
        Vector ab = b - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y;
        if (len2 < 1e-9) return Length(p - a);
        double t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1);
        return Length(p - (a + ab * t));
    }

    public static double DistanceToPolyline(Point p, IReadOnlyList<Point> pts)
    {
        double best = double.MaxValue;
        for (int i = 1; i < pts.Count; i++)
            best = Math.Min(best, DistanceToSegment(p, pts[i - 1], pts[i]));
        return best;
    }
}
