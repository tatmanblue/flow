using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;

namespace Flow.Model;

/// <summary>Visual shape of a node.</summary>
public enum NodeShape
{
    /// <summary>A process step (rectangle).</summary>
    Box,
    /// <summary>A start / end terminal (pill).</summary>
    Rounded,
    /// <summary>A decision (diamond).</summary>
    Decision,
    /// <summary>A connector / state (ellipse).</summary>
    Ellipse,
}

/// <summary>How an edge is routed between its two nodes.</summary>
public enum EdgeStyle
{
    Straight,
    Elbow,
}

public sealed class Node
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 140;
    public double Height { get; set; } = 60;
    public string Text { get; set; } = "";
    public NodeShape Shape { get; set; } = NodeShape.Box;
    public string Fill { get; set; } = "#FFFFFF";

    [JsonIgnore] public Rect Bounds => new(X, Y, Width, Height);
    [JsonIgnore] public Point Center => new(X + Width / 2, Y + Height / 2);

    /// <summary>True when <paramref name="p"/> (world coordinates) is inside the node's shape.</summary>
    public bool Contains(Point p)
    {
        if (!Bounds.Contains(p)) return false;
        Point c = Center;
        double a = Width / 2, b = Height / 2;
        double dx = (p.X - c.X) / a, dy = (p.Y - c.Y) / b;
        return Shape switch
        {
            NodeShape.Decision => Math.Abs(dx) + Math.Abs(dy) <= 1.0,
            NodeShape.Ellipse => dx * dx + dy * dy <= 1.0,
            _ => true,
        };
    }
}

public sealed class Edge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid From { get; set; }
    public Guid To { get; set; }
    public string Label { get; set; } = "";
    public EdgeStyle Style { get; set; } = EdgeStyle.Straight;
}

public sealed class Diagram
{
    public int FormatVersion { get; set; } = 1;
    public List<Node> Nodes { get; set; } = [];
    public List<Edge> Edges { get; set; } = [];

    public Node? FindNode(Guid id)
    {
        foreach (Node n in Nodes)
            if (n.Id == id) return n;
        return null;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);

    public static Diagram Deserialize(string json)
    {
        Diagram d = JsonSerializer.Deserialize<Diagram>(json, JsonOptions) ?? new Diagram();
        d.Nodes ??= [];
        d.Edges ??= [];
        foreach (Node n in d.Nodes)
        {
            n.Text ??= "";
            n.Fill ??= "#FFFFFF";
            n.Width = Math.Max(n.Width, 20);
            n.Height = Math.Max(n.Height, 20);
        }
        // Drop edges that point at nodes which no longer exist.
        HashSet<Guid> ids = d.Nodes.Select(n => n.Id).ToHashSet();
        d.Edges.RemoveAll(e => !ids.Contains(e.From) || !ids.Contains(e.To) || e.From == e.To);
        foreach (Edge e in d.Edges) e.Label ??= "";
        return d;
    }

    public static async Task<Diagram> LoadAsync(Stream stream)
    {
        using StreamReader reader = new StreamReader(stream);
        return Deserialize(await reader.ReadToEndAsync());
    }

    public async Task SaveAsync(Stream stream)
    {
        if (stream.CanSeek) stream.SetLength(0);
        await using StreamWriter writer = new StreamWriter(stream);
        await writer.WriteAsync(Serialize());
    }
}
