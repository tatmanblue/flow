using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Flow.Model;

namespace Flow.Controls;

/// <summary>
/// Interactive diagram surface: draws the diagram and handles selecting, moving, resizing,
/// connecting, inline text editing, panning and zooming.
/// </summary>
public sealed class DiagramView : Panel
{
    private const double GRID_SNAP = 10;
    private const double GRID_DRAW = 20;
    private const double HANDLE_SIZE = 8;     // screen pixels
    private const double PORT_OFFSET = 16;    // screen pixels outside the node
    private const double PORT_RADIUS = 5.5;   // screen pixels
    private const double HIT_TOLERANCE = 6;   // screen pixels
    private const double MIN_NODE_WIDTH = 40;
    private const double MIN_NODE_HEIGHT = 30;
    private const double MIN_ZOOM = 0.2;
    private const double MAX_ZOOM = 4;

    private static readonly string[] DECISION_LABELS = ["Yes", "No"];

    private enum DragMode { None, Pan, Move, Resize, Connect, Marquee }

    private Diagram diagram = new();
    private readonly HashSet<Node> selected = [];
    private Edge? selectedEdge;
    private readonly UndoStack undo = new();

    private double zoom = 1;
    private Vector pan = new(40, 40);

    private DragMode mode;
    private Point pressScreen, pressWorld, currentWorld, lastScreen;
    private readonly Dictionary<Node, Point> moveStart = [];
    private Node? moveAnchor;
    private Node? resizeNode;
    private int resizeHandle;
    private Rect resizeStart;
    private Node? connectFrom, connectTarget;
    private Node? hover;
    private string? dragSnapshot;
    private bool dragChanged;
    private bool spaceDown;
    private List<Node>? marqueeBase;

    private readonly Surface surface;
    private readonly TextBox editor;
    private bool editing;
    private Node? editNode;
    private Edge? editEdge;

    private readonly IPen gridPen = new Pen(new SolidColorBrush(Color.Parse("#E6E9EE")), 1);
    private readonly IPen gridMajorPen = new Pen(new SolidColorBrush(Color.Parse("#D9DDE4")), 1);
    private readonly IBrush marqueeFill = new SolidColorBrush(Color.FromArgb(30, 47, 128, 237));
    private readonly IBrush HANDLE_FILL = Brushes.White;

    private static readonly Cursor ArrowCursor = new(StandardCursorType.Arrow);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor CrossCursor = new(StandardCursorType.Cross);
    private static readonly Cursor NsCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor WeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor NwseCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor NeswCursor = new(StandardCursorType.TopRightCorner);

    /// <summary>Raised when the set of selected items changes.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when the diagram content changes (makes the document dirty).</summary>
    public event EventHandler? DiagramChanged;

    /// <summary>Raised when zoom changes.</summary>
    public event EventHandler? ViewChanged;

    public DiagramView()
    {
        Focusable = true;
        ClipToBounds = true;
        Background = new SolidColorBrush(Color.Parse("#F7F8FA"));
        surface = new Surface(this);
        Children.Add(surface);

        editor = new TextBox
        {
            IsVisible = false,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(4, 2),
        };
        editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        editor.LostFocus += (_, _) => CommitEdit();
        Children.Add(editor);
    }

    // ------------------------------------------------------------------ public API

    public Diagram Diagram => diagram;
    public double Zoom => zoom;
    public IReadOnlyCollection<Node> SelectedNodes => selected;
    public Edge? SelectedEdge => selectedEdge;
    public bool CanUndo => undo.CanUndo;
    public bool CanRedo => undo.CanRedo;
    public bool HasSelection => selected.Count > 0 || selectedEdge is not null;

    private bool snapToGrid = true;
    public bool SnapToGrid
    {
        get => snapToGrid;
        set => snapToGrid = value;
    }

    private bool showGrid = true;
    public bool ShowGrid
    {
        get => showGrid;
        set { showGrid = value; InvalidateVisual(); }
    }

    /// <summary>Replaces the diagram being edited and clears undo history.</summary>
    public void LoadDiagram(Diagram diagram)
    {
        CancelEdit();
        this.diagram = diagram;
        selected.Clear();
        selectedEdge = null;
        hover = null;
        undo.Clear();
        if (Bounds.Width > 0 && diagram.Nodes.Count > 0) FitToContent();
        else ResetView();
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Serializes the current diagram (for undo snapshots).</summary>
    public string CaptureSnapshot() => diagram.Serialize();

    /// <summary>Pushes a previously captured snapshot onto the undo stack.</summary>
    public void PushUndo(string snapshot) => undo.Push(snapshot);

    /// <summary>Records the current state so the next change can be undone.</summary>
    public void Checkpoint() => undo.Push(CaptureSnapshot());

    /// <summary>Redraws and reports a content change (call after mutating the diagram directly).</summary>
    public void NotifyChanged()
    {
        InvalidateVisual();
        DiagramChanged?.Invoke(this, EventArgs.Empty);
    }

    public Node AddNode(NodeShape shape, Point? worldCenter = null)
    {
        Checkpoint();
        (double w, double h, string text, string fill) = shape switch
        {
            NodeShape.Rounded => (140.0, 50.0, "Start", "#DDF5E3"),
            NodeShape.Decision => (150.0, 90.0, "Decision?", "#FFF4CC"),
            NodeShape.Ellipse => (80.0, 80.0, "", "#DCEBFF"),
            _ => (140.0, 60.0, "Step", "#FFFFFF"),
        };
        Point center = worldCenter ?? ToWorld(new Point(Bounds.Width / 2, Bounds.Height / 2));
        Node node = new Node
        {
            Shape = shape, Width = w, Height = h, Text = text, Fill = fill,
            X = SnapValue(center.X - w / 2), Y = SnapValue(center.Y - h / 2),
        };
        // Don't drop a new node exactly on top of an existing one.
        while (diagram.Nodes.Any(n => Math.Abs(n.X - node.X) < 1 && Math.Abs(n.Y - node.Y) < 1))
        {
            node.X += 20;
            node.Y += 20;
        }
        diagram.Nodes.Add(node);
        SelectOnly(node);
        NotifyChanged();
        return node;
    }

    public void DeleteSelection()
    {
        if (!HasSelection) return;
        Checkpoint();
        if (selectedEdge is not null) diagram.Edges.Remove(selectedEdge);
        if (selected.Count > 0)
        {
            HashSet<Guid> ids = selected.Select(n => n.Id).ToHashSet();
            diagram.Nodes.RemoveAll(n => ids.Contains(n.Id));
            diagram.Edges.RemoveAll(e => ids.Contains(e.From) || ids.Contains(e.To));
        }
        hover = null;
        ClearSelection();
        NotifyChanged();
    }

    public void Duplicate()
    {
        if (selected.Count == 0) return;
        Checkpoint();
        Dictionary<Guid, Node> map = new Dictionary<Guid, Node>();
        foreach (Node n in diagram.Nodes.Where(selected.Contains).ToList())
        {
            Node copy = new Node
            {
                X = n.X + 20, Y = n.Y + 20, Width = n.Width, Height = n.Height,
                Text = n.Text, Shape = n.Shape, Fill = n.Fill,
            };
            map[n.Id] = copy;
            diagram.Nodes.Add(copy);
        }
        // Copy edges that run between duplicated nodes.
        foreach (Edge e in diagram.Edges.ToList())
        {
            if (map.TryGetValue(e.From, out Node? f) && map.TryGetValue(e.To, out Node? t))
                diagram.Edges.Add(new Edge { From = f.Id, To = t.Id, Label = e.Label, Style = e.Style });
        }
        selected.Clear();
        selectedEdge = null;
        foreach (Node n in map.Values) selected.Add(n);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        NotifyChanged();
    }

    public void SelectAll()
    {
        selectedEdge = null;
        selected.Clear();
        foreach (Node n in diagram.Nodes) selected.Add(n);
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void BringToFront()
    {
        if (selected.Count == 0) return;
        Checkpoint();
        List<Node> moving = diagram.Nodes.Where(selected.Contains).ToList();
        diagram.Nodes.RemoveAll(selected.Contains);
        diagram.Nodes.AddRange(moving);
        NotifyChanged();
    }

    public void SendToBack()
    {
        if (selected.Count == 0) return;
        Checkpoint();
        List<Node> moving = diagram.Nodes.Where(selected.Contains).ToList();
        diagram.Nodes.RemoveAll(selected.Contains);
        diagram.Nodes.InsertRange(0, moving);
        NotifyChanged();
    }

    public void ReverseSelectedEdge()
    {
        if (selectedEdge is null) return;
        Checkpoint();
        (selectedEdge.From, selectedEdge.To) = (selectedEdge.To, selectedEdge.From);
        NotifyChanged();
    }

    public void Undo() => ApplyHistory(undo.Undo(CaptureSnapshot()));
    public void Redo() => ApplyHistory(undo.Redo(CaptureSnapshot()));

    private void ApplyHistory(string? snapshot)
    {
        if (snapshot is null) return;
        CancelEdit();
        HashSet<Guid> selectedIds = selected.Select(n => n.Id).ToHashSet();
        Guid? edgeId = selectedEdge?.Id;
        diagram = Diagram.Deserialize(snapshot);
        selected.Clear();
        foreach (Node n in diagram.Nodes)
            if (selectedIds.Contains(n.Id)) selected.Add(n);
        selectedEdge = edgeId is null ? null : diagram.Edges.FirstOrDefault(e => e.Id == edgeId);
        hover = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        NotifyChanged();
    }

    public void BeginEditSelected()
    {
        if (selectedEdge is not null) BeginEdit(selectedEdge);
        else if (selected.Count == 1) BeginEdit(selected.First());
    }

    public void ZoomIn() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1.2);
    public void ZoomOut() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / 1.2);

    public void ResetView()
    {
        zoom = 1;
        pan = new Vector(40, 40);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ActualSize() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / zoom);

    public void FitToContent()
    {
        Rect? content = ContentBounds();
        if (content is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            ResetView();
            return;
        }
        Rect b = content.Value.Inflate(40);
        zoom = Math.Clamp(Math.Min(Bounds.Width / b.Width, Bounds.Height / b.Height), MIN_ZOOM, 1.5);
        pan = new Vector(Bounds.Width / 2 - b.Center.X * zoom, Bounds.Height / 2 - b.Center.Y * zoom);
        InvalidateArrange();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Renders the whole diagram to a PNG at 2x resolution.</summary>
    public bool ExportPng(Stream stream)
    {
        Rect? content = ContentBounds();
        if (content is null) return false;
        Rect b = content.Value.Inflate(24);
        const double SCALE = 2;
        PixelSize size = new PixelSize((int)Math.Ceiling(b.Width * SCALE), (int)Math.Ceiling(b.Height * SCALE));
        using RenderTargetBitmap bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        using (DrawingContext ctx = bitmap.CreateDrawingContext())
        {
            ctx.FillRectangle(Brushes.White, new Rect(0, 0, size.Width, size.Height));
            using (ctx.PushTransform(Matrix.CreateTranslation(-b.X, -b.Y) * Matrix.CreateScale(SCALE, SCALE)))
                DiagramRenderer.Draw(ctx, diagram);
        }
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return true;
    }

    private Rect? ContentBounds()
    {
        if (diagram.Nodes.Count == 0) return null;
        Rect r = diagram.Nodes[0].Bounds;
        foreach (Node n in diagram.Nodes) r = r.Union(n.Bounds);
        foreach (Edge e in diagram.Edges)
        {
            List<Point>? pts = Geo.EdgePoints(diagram, e);
            if (pts is null) continue;
            foreach (Point p in pts) r = r.Union(new Rect(p, new Size(0.1, 0.1)));
            if (!string.IsNullOrWhiteSpace(e.Label))
                r = r.Union(DiagramRenderer.LabelRect(e.Label, Geo.Midpoint(pts)));
        }
        return r;
    }

    // ------------------------------------------------------------------ coordinates

    private Point ToWorld(Point s) => new((s.X - pan.X) / zoom, (s.Y - pan.Y) / zoom);
    private Point ToScreen(Point w) => new(w.X * zoom + pan.X, w.Y * zoom + pan.Y);
    private Rect ToScreen(Rect r) => new(ToScreen(r.TopLeft), ToScreen(r.BottomRight));
    private double Px(double screenPixels) => screenPixels / zoom;
    private double SnapValue(double v) => snapToGrid ? Math.Round(v / GRID_SNAP) * GRID_SNAP : v;

    private void ZoomAt(Point screen, double factor)
    {
        double newZoom = Math.Clamp(zoom * factor, MIN_ZOOM, MAX_ZOOM);
        if (Math.Abs(newZoom - zoom) < 1e-6) return;
        Point world = ToWorld(screen);
        zoom = newZoom;
        pan = new Vector(screen.X - world.X * zoom, screen.Y - world.Y * zoom);
        if (editing) { editor.FontSize = EditorFontSize(); InvalidateArrange(); }
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ selection

    private void SelectOnly(Node n)
    {
        selected.Clear();
        selected.Add(n);
        selectedEdge = null;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectEdge(Edge e)
    {
        selected.Clear();
        selectedEdge = e;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSelection()
    {
        if (!HasSelection) return;
        selected.Clear();
        selectedEdge = null;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ hit testing

    private Node? HitNode(Point w, Node? exclude = null)
    {
        for (int i = diagram.Nodes.Count - 1; i >= 0; i--)
        {
            Node n = diagram.Nodes[i];
            if (!ReferenceEquals(n, exclude) && n.Contains(w)) return n;
        }
        return null;
    }

    /// <summary>Topmost node whose bounds, grown to include its connection ports, contain the point.</summary>
    private Node? HitNodeArea(Point w)
    {
        double grow = Px(PORT_OFFSET + PORT_RADIUS + 2);
        for (int i = diagram.Nodes.Count - 1; i >= 0; i--)
        {
            Node n = diagram.Nodes[i];
            if (n.Bounds.Inflate(grow).Contains(w)) return n;
        }
        return null;
    }

    private Edge? HitEdge(Point w)
    {
        double tol = Px(HIT_TOLERANCE);
        for (int i = diagram.Edges.Count - 1; i >= 0; i--)
        {
            Edge e = diagram.Edges[i];
            List<Point>? pts = Geo.EdgePoints(diagram, e);
            if (pts is null) continue;
            if (Geo.DistanceToPolyline(w, pts) <= tol) return e;
            if (!string.IsNullOrWhiteSpace(e.Label) &&
                DiagramRenderer.LabelRect(e.Label, Geo.Midpoint(pts)).Contains(w)) return e;
        }
        return null;
    }

    private static Point[] HandlePositions(Rect r) =>
    [
        r.TopLeft, new(r.Center.X, r.Top), r.TopRight, new(r.Right, r.Center.Y),
        r.BottomRight, new(r.Center.X, r.Bottom), r.BottomLeft, new(r.Left, r.Center.Y),
    ];

    private int HitHandle(Node n, Point w)
    {
        Point[] pts = HandlePositions(n.Bounds);
        double half = Px(HANDLE_SIZE / 2 + 2);
        for (int i = 0; i < pts.Length; i++)
            if (Math.Abs(w.X - pts[i].X) <= half && Math.Abs(w.Y - pts[i].Y) <= half) return i;
        return -1;
    }

    private Point[] PortPositions(Node n)
    {
        Rect r = n.Bounds;
        double o = Px(PORT_OFFSET);
        return
        [
            new(r.Center.X, r.Top - o), new(r.Right + o, r.Center.Y),
            new(r.Center.X, r.Bottom + o), new(r.Left - o, r.Center.Y),
        ];
    }

    private IEnumerable<Node> NodesShowingPorts()
    {
        if (hover is not null && diagram.Nodes.Contains(hover)) yield return hover;
        if (selected.Count == 1 && !ReferenceEquals(selected.First(), hover)) yield return selected.First();
    }

    private Node? HitPort(Point w)
    {
        double r = Px(PORT_RADIUS + 3);
        foreach (Node n in NodesShowingPorts())
            foreach (Point p in PortPositions(n))
                if (Geo.Length(w - p) <= r) return n;
        return null;
    }

    private static Cursor HandleCursor(int h) => h switch
    {
        0 or 4 => NwseCursor,
        2 or 6 => NeswCursor,
        1 or 5 => NsCursor,
        _ => WeCursor,
    };

    // ------------------------------------------------------------------ pointer input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (IsFromEditor(e)) return;
        if (editing) CommitEdit();
        Focus();

        PointerPoint point = e.GetCurrentPoint(this);
        PointerPointProperties props = point.Properties;
        Point s = point.Position;
        Point w = ToWorld(s);
        pressScreen = lastScreen = s;
        pressWorld = currentWorld = w;
        dragChanged = false;

        if (props.IsMiddleButtonPressed || props.IsRightButtonPressed || (props.IsLeftButtonPressed && spaceDown))
        {
            mode = DragMode.Pan;
            Cursor = HandCursor;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;

        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Handled = true;

        if (e.ClickCount >= 2)
        {
            HandleDoubleClick(w);
            return;
        }

        // 1. Resize handles of a single selected node.
        if (selected.Count == 1 && selectedEdge is null)
        {
            Node n = selected.First();
            int h = HitHandle(n, w);
            if (h >= 0)
            {
                mode = DragMode.Resize;
                resizeNode = n;
                resizeHandle = h;
                resizeStart = n.Bounds;
                dragSnapshot = CaptureSnapshot();
                e.Pointer.Capture(this);
                return;
            }
        }

        // 2. Connection ports: drag out a new arrow.
        Node? portNode = HitPort(w);
        if (portNode is not null)
        {
            mode = DragMode.Connect;
            connectFrom = portNode;
            connectTarget = null;
            Cursor = CrossCursor;
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }

        // 3. Nodes: select and start moving.
        Node? node = HitNode(w);
        if (node is not null)
        {
            if (shift)
            {
                if (!selected.Remove(node)) selected.Add(node);
                selectedEdge = null;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (!selected.Contains(node))
            {
                SelectOnly(node);
            }

            if (selected.Contains(node))
            {
                mode = DragMode.Move;
                moveAnchor = node;
                moveStart.Clear();
                foreach (Node n in selected) moveStart[n] = new Point(n.X, n.Y);
                dragSnapshot = CaptureSnapshot();
                e.Pointer.Capture(this);
            }
            InvalidateVisual();
            return;
        }

        // 4. Edges.
        Edge? edge = HitEdge(w);
        if (edge is not null)
        {
            SelectEdge(edge);
            return;
        }

        // 5. Empty space: rubber-band selection.
        if (!shift) ClearSelection();
        marqueeBase = shift ? selected.ToList() : null;
        mode = DragMode.Marquee;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    private bool IsFromEditor(RoutedEventArgs e) =>
        e.Source is Visual v && (ReferenceEquals(v, editor) || editor.IsVisualAncestorOf(v));

    private void HandleDoubleClick(Point w)
    {
        mode = DragMode.None;
        Node? node = HitNode(w);
        if (node is not null)
        {
            SelectOnly(node);
            BeginEdit(node);
            return;
        }
        Edge? edge = HitEdge(w);
        if (edge is not null)
        {
            SelectEdge(edge);
            BeginEdit(edge);
            return;
        }
        Node created = AddNode(NodeShape.Box, w);
        BeginEdit(created);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (mode == DragMode.None && IsFromEditor(e)) return;
        Point s = e.GetPosition(this);
        Point w = ToWorld(s);
        currentWorld = w;

        switch (mode)
        {
            case DragMode.Pan:
                pan += s - lastScreen;
                InvalidateArrange();
                InvalidateVisual();
                break;

            case DragMode.Move:
                MoveSelection(w);
                break;

            case DragMode.Resize:
                ResizeNode(w);
                break;

            case DragMode.Connect:
                connectTarget = HitNode(w, connectFrom);
                InvalidateVisual();
                break;

            case DragMode.Marquee:
                UpdateMarqueeSelection();
                InvalidateVisual();
                break;

            default:
                UpdateHover(w);
                break;
        }
        lastScreen = s;
    }

    private void UpdateHover(Point w)
    {
        Node? hover = HitNodeArea(w);
        if (!ReferenceEquals(hover, this.hover))
        {
            this.hover = hover;
            InvalidateVisual();
        }

        if (spaceDown) { Cursor = HandCursor; return; }
        if (selected.Count == 1 && selectedEdge is null)
        {
            int h = HitHandle(selected.First(), w);
            if (h >= 0) { Cursor = HandleCursor(h); return; }
        }
        if (HitPort(w) is not null) Cursor = CrossCursor;
        else if (HitNode(w) is not null) Cursor = MoveCursor;
        else if (HitEdge(w) is not null) Cursor = HandCursor;
        else Cursor = ArrowCursor;
    }

    private void MoveSelection(Point w)
    {
        if (moveAnchor is null) return;
        Vector delta = w - pressWorld;
        Point anchorStart = moveStart[moveAnchor];
        // Snap the grabbed node; move everything else by the same amount.
        double dx = SnapValue(anchorStart.X + delta.X) - anchorStart.X;
        double dy = SnapValue(anchorStart.Y + delta.Y) - anchorStart.Y;
        foreach ((Node n, Point start) in moveStart)
        {
            n.X = start.X + dx;
            n.Y = start.Y + dy;
        }
        if (Math.Abs(dx) > 0 || Math.Abs(dy) > 0) dragChanged = true;
        InvalidateVisual();
    }

    private void ResizeNode(Point w)
    {
        if (resizeNode is null) return;
        Vector d = w - pressWorld;
        Rect s = resizeStart;
        double l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
        int h = resizeHandle;

        if (h is 0 or 6 or 7) l = Math.Min(SnapValue(s.Left + d.X), r - MIN_NODE_WIDTH);
        if (h is 2 or 3 or 4) r = Math.Max(SnapValue(s.Right + d.X), l + MIN_NODE_WIDTH);
        if (h is 0 or 1 or 2) t = Math.Min(SnapValue(s.Top + d.Y), b - MIN_NODE_HEIGHT);
        if (h is 4 or 5 or 6) b = Math.Max(SnapValue(s.Bottom + d.Y), t + MIN_NODE_HEIGHT);

        resizeNode.X = l;
        resizeNode.Y = t;
        resizeNode.Width = r - l;
        resizeNode.Height = b - t;
        dragChanged = true;
        InvalidateVisual();
    }

    private Rect MarqueeRect() => new(
        new Point(Math.Min(pressWorld.X, currentWorld.X), Math.Min(pressWorld.Y, currentWorld.Y)),
        new Point(Math.Max(pressWorld.X, currentWorld.X), Math.Max(pressWorld.Y, currentWorld.Y)));

    private void UpdateMarqueeSelection()
    {
        Rect rect = MarqueeRect();
        selected.Clear();
        selectedEdge = null;
        if (marqueeBase is not null) foreach (Node n in marqueeBase) selected.Add(n);
        foreach (Node n in diagram.Nodes)
            if (rect.Intersects(n.Bounds)) selected.Add(n);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (mode == DragMode.None && IsFromEditor(e)) return;
        FinishDrag(e.GetPosition(this));
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (mode != DragMode.None) FinishDrag(lastScreen);
    }

    private void FinishDrag(Point screen)
    {
        DragMode mode = this.mode;
        this.mode = DragMode.None;
        switch (mode)
        {
            case DragMode.Move:
            case DragMode.Resize:
                if (dragChanged && dragSnapshot is not null)
                {
                    undo.Push(dragSnapshot);
                    DiagramChanged?.Invoke(this, EventArgs.Empty);
                }
                break;

            case DragMode.Connect:
                FinishConnect(screen);
                break;

            case DragMode.Marquee:
                marqueeBase = null;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                break;
        }
        dragSnapshot = null;
        moveAnchor = null;
        resizeNode = null;
        moveStart.Clear();
        UpdateHover(ToWorld(screen));
        InvalidateVisual();
    }

    private void FinishConnect(Point screen)
    {
        Node? from = connectFrom;
        Node? target = connectTarget;
        connectFrom = null;
        connectTarget = null;
        if (from is null) return;

        if (target is not null && !ReferenceEquals(target, from))
        {
            Edge? existing = diagram.Edges.FirstOrDefault(x => x.From == from.Id && x.To == target.Id);
            if (existing is not null)
            {
                SelectEdge(existing);
                return;
            }
            Checkpoint();
            Edge edge = CreateEdge(from, target);
            SelectEdge(edge);
            NotifyChanged();
            return;
        }

        // Dropped on empty canvas: create a new box there and connect to it.
        if (target is null && Geo.Length(screen - pressScreen) > 40 && HitNode(ToWorld(screen)) is null)
        {
            Node created = AddNode(NodeShape.Box, ToWorld(screen)); // AddNode records the undo step
            CreateEdge(from, created);
            SelectOnly(created);
            NotifyChanged();
        }
    }

    private Edge CreateEdge(Node from, Node to)
    {
        Edge edge = new Edge { From = from.Id, To = to.Id };
        // Outgoing arrows from a decision are labeled Yes / No automatically.
        if (from.Shape == NodeShape.Decision)
        {
            HashSet<string> used = diagram.Edges.Where(x => x.From == from.Id).Select(x => x.Label).ToHashSet();
            edge.Label = DECISION_LABELS.FirstOrDefault(l => !used.Contains(l)) ?? "";
        }
        diagram.Edges.Add(edge);
        return edge;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (mode == DragMode.None && hover is not null)
        {
            hover = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        KeyModifiers mods = e.KeyModifiers;
        if (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Meta))
        {
            ZoomAt(e.GetPosition(this), Math.Pow(1.1, e.Delta.Y));
        }
        else
        {
            Vector delta = e.Delta;
            if (mods.HasFlag(KeyModifiers.Shift) && Math.Abs(delta.X) < 1e-6) delta = new Vector(delta.Y, 0);
            pan += delta * 40;
            InvalidateArrange();
            InvalidateVisual();
        }
        e.Handled = true;
    }

    // ------------------------------------------------------------------ keyboard input

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !ReferenceEquals(e.Source, this)) return; // ignore keys bubbling from the text editor

        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? GRID_SNAP * 2 : (snapToGrid ? GRID_SNAP : 1);
        switch (e.Key)
        {
            case Key.Delete:
            case Key.Back:
                DeleteSelection();
                e.Handled = true;
                break;
            case Key.Left: Nudge(-step, 0); e.Handled = true; break;
            case Key.Right: Nudge(step, 0); e.Handled = true; break;
            case Key.Up: Nudge(0, -step); e.Handled = true; break;
            case Key.Down: Nudge(0, step); e.Handled = true; break;
            case Key.F2:
            case Key.Enter:
                BeginEditSelected();
                e.Handled = true;
                break;
            case Key.Escape:
                if (mode == DragMode.Connect) { mode = DragMode.None; connectFrom = null; InvalidateVisual(); }
                else ClearSelection();
                e.Handled = true;
                break;
            case Key.Space:
                spaceDown = true;
                Cursor = HandCursor;
                e.Handled = true;
                break;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space)
        {
            spaceDown = false;
            Cursor = ArrowCursor;
        }
    }

    private void Nudge(double dx, double dy)
    {
        if (selected.Count == 0) return;
        Checkpoint();
        foreach (Node n in selected)
        {
            n.X += dx;
            n.Y += dy;
        }
        NotifyChanged();
    }

    // ------------------------------------------------------------------ inline text editor

    private double EditorFontSize() => Math.Clamp(DiagramRenderer.NODE_FONT_SIZE * zoom, 8, 48);

    private void BeginEdit(Node n)
    {
        CommitEdit();
        editNode = n;
        editEdge = null;
        ShowEditor(n.Text);
    }

    private void BeginEdit(Edge e)
    {
        CommitEdit();
        editEdge = e;
        editNode = null;
        ShowEditor(e.Label);
    }

    private void ShowEditor(string text)
    {
        editing = true;
        editor.Text = text;
        editor.FontSize = EditorFontSize();
        editor.IsVisible = true;
        InvalidateArrange();
        Dispatcher.UIThread.Post(() =>
        {
            editor.Focus();
            editor.SelectAll();
        }, DispatcherPriority.Input);
    }

    private Rect EditorRect()
    {
        if (editNode is not null)
        {
            Rect r = ToScreen(editNode.Bounds);
            double w = Math.Max(r.Width, 90), h = Math.Max(r.Height, 34);
            return new Rect(r.Center.X - w / 2, r.Center.Y - h / 2, w, h);
        }
        if (editEdge is not null)
        {
            List<Point>? pts = Geo.EdgePoints(diagram, editEdge);
            Point mid = pts is null ? new Point() : ToScreen(Geo.Midpoint(pts));
            double w = Math.Max(120 * zoom, 100), h = Math.Max(32 * zoom, 32);
            return new Rect(mid.X - w / 2, mid.Y - h / 2, w, h);
        }
        return default;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            CommitEdit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelEdit();
            e.Handled = true;
        }
    }

    private void CommitEdit()
    {
        if (!editing) return;
        string text = editor.Text ?? "";
        Node? node = editNode;
        Edge? edge = editEdge;
        HideEditor();

        if (node is not null && node.Text != text)
        {
            Checkpoint();
            node.Text = text;
            NotifyChanged();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (edge is not null && edge.Label != text)
        {
            Checkpoint();
            edge.Label = text.Trim();
            NotifyChanged();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void CancelEdit()
    {
        if (!editing) return;
        HideEditor();
    }

    private void HideEditor()
    {
        editing = false;
        editNode = null;
        editEdge = null;
        editor.IsVisible = false;
        Focus();
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ layout & rendering

    protected override Size MeasureOverride(Size availableSize)
    {
        surface.Measure(availableSize);
        editor.Measure(Size.Infinity);
        return new Size();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        surface.Arrange(new Rect(finalSize));
        editor.Arrange(editing ? EditorRect() : new Rect());
        return finalSize;
    }

    /// <summary>Redraws the diagram surface.</summary>
    public new void InvalidateVisual() => surface?.InvalidateVisual();

    /// <summary>
    /// Panel.Render is sealed, so drawing happens in this child control, which sits
    /// underneath the inline text editor. Pointer input bubbles up to the DiagramView.
    /// </summary>
    private sealed class Surface(DiagramView owner) : Control
    {
        public override void Render(DrawingContext ctx) => owner.RenderDiagram(ctx);
    }

    private void RenderDiagram(DrawingContext ctx)
    {
        if (showGrid) DrawGrid(ctx);

        using (ctx.PushTransform(Matrix.CreateScale(zoom, zoom) * Matrix.CreateTranslation(pan.X, pan.Y)))
        {
            DiagramRenderer.Draw(ctx, diagram, selectedEdge);
            DrawOverlays(ctx);
        }
    }

    private void DrawGrid(DrawingContext ctx)
    {
        double step = GRID_DRAW * zoom;
        if (step < 6) return;
        double w = Bounds.Width, h = Bounds.Height;
        double startX = pan.X % step; if (startX < 0) startX += step;
        double startY = pan.Y % step; if (startY < 0) startY += step;
        long firstCol = (long)Math.Round((startX - pan.X) / step);
        long firstRow = (long)Math.Round((startY - pan.Y) / step);

        long i = firstCol;
        for (double x = startX; x < w; x += step, i++)
            ctx.DrawLine(i % 5 == 0 ? gridMajorPen : gridPen, new Point(x, 0), new Point(x, h));
        i = firstRow;
        for (double y = startY; y < h; y += step, i++)
            ctx.DrawLine(i % 5 == 0 ? gridMajorPen : gridPen, new Point(0, y), new Point(w, y));
    }

    private void DrawOverlays(DrawingContext ctx)
    {
        Pen selPen = new Pen(DiagramRenderer.AccentBrush, Px(2));

        foreach (Node n in selected)
            DiagramRenderer.DrawNodeShape(ctx, n, null, selPen);

        // Resize handles for a single selected node.
        if (selected.Count == 1 && selectedEdge is null && mode != DragMode.Connect)
        {
            Pen handlePen = new Pen(DiagramRenderer.AccentBrush, Px(1.5));
            double hs = Px(HANDLE_SIZE);
            foreach (Point p in HandlePositions(selected.First().Bounds))
                ctx.DrawRectangle(HANDLE_FILL, handlePen, new Rect(p.X - hs / 2, p.Y - hs / 2, hs, hs));
        }

        // Connection ports on the hovered / selected node.
        if (mode is DragMode.None)
        {
            Pen portPen = new Pen(Brushes.White, Px(1.5));
            foreach (Node n in NodesShowingPorts())
                foreach (Point p in PortPositions(n))
                    ctx.DrawEllipse(DiagramRenderer.AccentBrush, portPen, p, Px(PORT_RADIUS), Px(PORT_RADIUS));
        }

        // Arrow being dragged out.
        if (mode == DragMode.Connect && connectFrom is not null)
        {
            Point end;
            if (connectTarget is not null)
            {
                DiagramRenderer.DrawNodeShape(ctx, connectTarget, null, new Pen(DiagramRenderer.AccentBrush, Px(3)));
                end = Geo.Boundary(connectTarget, connectFrom.Center - connectTarget.Center);
            }
            else end = currentWorld;

            Point start = Geo.Boundary(connectFrom, end - connectFrom.Center);
            Pen dash = new Pen(DiagramRenderer.AccentBrush, 1.5, new DashStyle([4, 3], 0));
            DiagramRenderer.DrawArrow(ctx, [start, end], dash, DiagramRenderer.AccentBrush);
        }

        if (mode == DragMode.Marquee)
        {
            Rect r = MarqueeRect();
            ctx.DrawRectangle(marqueeFill, new Pen(DiagramRenderer.AccentBrush, Px(1)), r);
        }
    }
}
