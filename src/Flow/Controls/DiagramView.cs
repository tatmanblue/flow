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
    private const double GridSnap = 10;
    private const double GridDraw = 20;
    private const double HandleSize = 8;     // screen pixels
    private const double PortOffset = 16;    // screen pixels outside the node
    private const double PortRadius = 5.5;   // screen pixels
    private const double HitTolerance = 6;   // screen pixels
    private const double MinNodeWidth = 40;
    private const double MinNodeHeight = 30;
    private const double MinZoom = 0.2;
    private const double MaxZoom = 4;

    private static readonly string[] DecisionLabels = ["Yes", "No"];

    private enum DragMode { None, Pan, Move, Resize, Connect, Marquee }

    private Diagram _diagram = new();
    private readonly HashSet<Node> _selected = [];
    private Edge? _selectedEdge;
    private readonly UndoStack _undo = new();

    private double _zoom = 1;
    private Vector _pan = new(40, 40);

    private DragMode _mode;
    private Point _pressScreen, _pressWorld, _currentWorld, _lastScreen;
    private readonly Dictionary<Node, Point> _moveStart = [];
    private Node? _moveAnchor;
    private Node? _resizeNode;
    private int _resizeHandle;
    private Rect _resizeStart;
    private Node? _connectFrom, _connectTarget;
    private Node? _hover;
    private string? _dragSnapshot;
    private bool _dragChanged;
    private bool _spaceDown;
    private List<Node>? _marqueeBase;

    private readonly Surface _surface;
    private readonly TextBox _editor;
    private bool _editing;
    private Node? _editNode;
    private Edge? _editEdge;

    private readonly IPen _gridPen = new Pen(new SolidColorBrush(Color.Parse("#E6E9EE")), 1);
    private readonly IPen _gridMajorPen = new Pen(new SolidColorBrush(Color.Parse("#D9DDE4")), 1);
    private readonly IBrush _marqueeFill = new SolidColorBrush(Color.FromArgb(30, 47, 128, 237));
    private readonly IBrush _handleFill = Brushes.White;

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
        _surface = new Surface(this);
        Children.Add(_surface);

        _editor = new TextBox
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
        _editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        _editor.LostFocus += (_, _) => CommitEdit();
        Children.Add(_editor);
    }

    // ------------------------------------------------------------------ public API

    public Diagram Diagram => _diagram;
    public double Zoom => _zoom;
    public IReadOnlyCollection<Node> SelectedNodes => _selected;
    public Edge? SelectedEdge => _selectedEdge;
    public bool CanUndo => _undo.CanUndo;
    public bool CanRedo => _undo.CanRedo;
    public bool HasSelection => _selected.Count > 0 || _selectedEdge is not null;

    private bool _snapToGrid = true;
    public bool SnapToGrid
    {
        get => _snapToGrid;
        set => _snapToGrid = value;
    }

    private bool _showGrid = true;
    public bool ShowGrid
    {
        get => _showGrid;
        set { _showGrid = value; InvalidateVisual(); }
    }

    /// <summary>Replaces the diagram being edited and clears undo history.</summary>
    public void LoadDiagram(Diagram diagram)
    {
        CancelEdit();
        _diagram = diagram;
        _selected.Clear();
        _selectedEdge = null;
        _hover = null;
        _undo.Clear();
        if (Bounds.Width > 0 && diagram.Nodes.Count > 0) FitToContent();
        else ResetView();
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Serializes the current diagram (for undo snapshots).</summary>
    public string CaptureSnapshot() => _diagram.Serialize();

    /// <summary>Pushes a previously captured snapshot onto the undo stack.</summary>
    public void PushUndo(string snapshot) => _undo.Push(snapshot);

    /// <summary>Records the current state so the next change can be undone.</summary>
    public void Checkpoint() => _undo.Push(CaptureSnapshot());

    /// <summary>Redraws and reports a content change (call after mutating the diagram directly).</summary>
    public void NotifyChanged()
    {
        InvalidateVisual();
        DiagramChanged?.Invoke(this, EventArgs.Empty);
    }

    public Node AddNode(NodeShape shape, Point? worldCenter = null)
    {
        Checkpoint();
        var (w, h, text, fill) = shape switch
        {
            NodeShape.Rounded => (140.0, 50.0, "Start", "#DDF5E3"),
            NodeShape.Decision => (150.0, 90.0, "Decision?", "#FFF4CC"),
            NodeShape.Ellipse => (80.0, 80.0, "", "#DCEBFF"),
            _ => (140.0, 60.0, "Step", "#FFFFFF"),
        };
        var center = worldCenter ?? ToWorld(new Point(Bounds.Width / 2, Bounds.Height / 2));
        var node = new Node
        {
            Shape = shape, Width = w, Height = h, Text = text, Fill = fill,
            X = SnapValue(center.X - w / 2), Y = SnapValue(center.Y - h / 2),
        };
        // Don't drop a new node exactly on top of an existing one.
        while (_diagram.Nodes.Any(n => Math.Abs(n.X - node.X) < 1 && Math.Abs(n.Y - node.Y) < 1))
        {
            node.X += 20;
            node.Y += 20;
        }
        _diagram.Nodes.Add(node);
        SelectOnly(node);
        NotifyChanged();
        return node;
    }

    public void DeleteSelection()
    {
        if (!HasSelection) return;
        Checkpoint();
        if (_selectedEdge is not null) _diagram.Edges.Remove(_selectedEdge);
        if (_selected.Count > 0)
        {
            var ids = _selected.Select(n => n.Id).ToHashSet();
            _diagram.Nodes.RemoveAll(n => ids.Contains(n.Id));
            _diagram.Edges.RemoveAll(e => ids.Contains(e.From) || ids.Contains(e.To));
        }
        _hover = null;
        ClearSelection();
        NotifyChanged();
    }

    public void Duplicate()
    {
        if (_selected.Count == 0) return;
        Checkpoint();
        var map = new Dictionary<Guid, Node>();
        foreach (var n in _diagram.Nodes.Where(_selected.Contains).ToList())
        {
            var copy = new Node
            {
                X = n.X + 20, Y = n.Y + 20, Width = n.Width, Height = n.Height,
                Text = n.Text, Shape = n.Shape, Fill = n.Fill,
            };
            map[n.Id] = copy;
            _diagram.Nodes.Add(copy);
        }
        // Copy edges that run between duplicated nodes.
        foreach (var e in _diagram.Edges.ToList())
        {
            if (map.TryGetValue(e.From, out var f) && map.TryGetValue(e.To, out var t))
                _diagram.Edges.Add(new Edge { From = f.Id, To = t.Id, Label = e.Label, Style = e.Style });
        }
        _selected.Clear();
        _selectedEdge = null;
        foreach (var n in map.Values) _selected.Add(n);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        NotifyChanged();
    }

    public void SelectAll()
    {
        _selectedEdge = null;
        _selected.Clear();
        foreach (var n in _diagram.Nodes) _selected.Add(n);
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void BringToFront()
    {
        if (_selected.Count == 0) return;
        Checkpoint();
        var moving = _diagram.Nodes.Where(_selected.Contains).ToList();
        _diagram.Nodes.RemoveAll(_selected.Contains);
        _diagram.Nodes.AddRange(moving);
        NotifyChanged();
    }

    public void SendToBack()
    {
        if (_selected.Count == 0) return;
        Checkpoint();
        var moving = _diagram.Nodes.Where(_selected.Contains).ToList();
        _diagram.Nodes.RemoveAll(_selected.Contains);
        _diagram.Nodes.InsertRange(0, moving);
        NotifyChanged();
    }

    public void ReverseSelectedEdge()
    {
        if (_selectedEdge is null) return;
        Checkpoint();
        (_selectedEdge.From, _selectedEdge.To) = (_selectedEdge.To, _selectedEdge.From);
        NotifyChanged();
    }

    public void Undo() => ApplyHistory(_undo.Undo(CaptureSnapshot()));
    public void Redo() => ApplyHistory(_undo.Redo(CaptureSnapshot()));

    private void ApplyHistory(string? snapshot)
    {
        if (snapshot is null) return;
        CancelEdit();
        var selectedIds = _selected.Select(n => n.Id).ToHashSet();
        var edgeId = _selectedEdge?.Id;
        _diagram = Diagram.Deserialize(snapshot);
        _selected.Clear();
        foreach (var n in _diagram.Nodes)
            if (selectedIds.Contains(n.Id)) _selected.Add(n);
        _selectedEdge = edgeId is null ? null : _diagram.Edges.FirstOrDefault(e => e.Id == edgeId);
        _hover = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        NotifyChanged();
    }

    public void BeginEditSelected()
    {
        if (_selectedEdge is not null) BeginEdit(_selectedEdge);
        else if (_selected.Count == 1) BeginEdit(_selected.First());
    }

    public void ZoomIn() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1.2);
    public void ZoomOut() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / 1.2);

    public void ResetView()
    {
        _zoom = 1;
        _pan = new Vector(40, 40);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ActualSize() => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), 1 / _zoom);

    public void FitToContent()
    {
        var content = ContentBounds();
        if (content is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            ResetView();
            return;
        }
        var b = content.Value.Inflate(40);
        _zoom = Math.Clamp(Math.Min(Bounds.Width / b.Width, Bounds.Height / b.Height), MinZoom, 1.5);
        _pan = new Vector(Bounds.Width / 2 - b.Center.X * _zoom, Bounds.Height / 2 - b.Center.Y * _zoom);
        InvalidateArrange();
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Renders the whole diagram to a PNG at 2x resolution.</summary>
    public bool ExportPng(Stream stream)
    {
        var content = ContentBounds();
        if (content is null) return false;
        var b = content.Value.Inflate(24);
        const double scale = 2;
        var size = new PixelSize((int)Math.Ceiling(b.Width * scale), (int)Math.Ceiling(b.Height * scale));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96, 96));
        using (var ctx = bitmap.CreateDrawingContext())
        {
            ctx.FillRectangle(Brushes.White, new Rect(0, 0, size.Width, size.Height));
            using (ctx.PushTransform(Matrix.CreateTranslation(-b.X, -b.Y) * Matrix.CreateScale(scale, scale)))
                DiagramRenderer.Draw(ctx, _diagram);
        }
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return true;
    }

    private Rect? ContentBounds()
    {
        if (_diagram.Nodes.Count == 0) return null;
        var r = _diagram.Nodes[0].Bounds;
        foreach (var n in _diagram.Nodes) r = r.Union(n.Bounds);
        foreach (var e in _diagram.Edges)
        {
            var pts = Geo.EdgePoints(_diagram, e);
            if (pts is null) continue;
            foreach (var p in pts) r = r.Union(new Rect(p, new Size(0.1, 0.1)));
            if (!string.IsNullOrWhiteSpace(e.Label))
                r = r.Union(DiagramRenderer.LabelRect(e.Label, Geo.Midpoint(pts)));
        }
        return r;
    }

    // ------------------------------------------------------------------ coordinates

    private Point ToWorld(Point s) => new((s.X - _pan.X) / _zoom, (s.Y - _pan.Y) / _zoom);
    private Point ToScreen(Point w) => new(w.X * _zoom + _pan.X, w.Y * _zoom + _pan.Y);
    private Rect ToScreen(Rect r) => new(ToScreen(r.TopLeft), ToScreen(r.BottomRight));
    private double Px(double screenPixels) => screenPixels / _zoom;
    private double SnapValue(double v) => _snapToGrid ? Math.Round(v / GridSnap) * GridSnap : v;

    private void ZoomAt(Point screen, double factor)
    {
        var newZoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(newZoom - _zoom) < 1e-6) return;
        var world = ToWorld(screen);
        _zoom = newZoom;
        _pan = new Vector(screen.X - world.X * _zoom, screen.Y - world.Y * _zoom);
        if (_editing) { _editor.FontSize = EditorFontSize(); InvalidateArrange(); }
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ selection

    private void SelectOnly(Node n)
    {
        _selected.Clear();
        _selected.Add(n);
        _selectedEdge = null;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SelectEdge(Edge e)
    {
        _selected.Clear();
        _selectedEdge = e;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSelection()
    {
        if (!HasSelection) return;
        _selected.Clear();
        _selectedEdge = null;
        InvalidateVisual();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ hit testing

    private Node? HitNode(Point w, Node? exclude = null)
    {
        for (int i = _diagram.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _diagram.Nodes[i];
            if (!ReferenceEquals(n, exclude) && n.Contains(w)) return n;
        }
        return null;
    }

    /// <summary>Topmost node whose bounds, grown to include its connection ports, contain the point.</summary>
    private Node? HitNodeArea(Point w)
    {
        double grow = Px(PortOffset + PortRadius + 2);
        for (int i = _diagram.Nodes.Count - 1; i >= 0; i--)
        {
            var n = _diagram.Nodes[i];
            if (n.Bounds.Inflate(grow).Contains(w)) return n;
        }
        return null;
    }

    private Edge? HitEdge(Point w)
    {
        double tol = Px(HitTolerance);
        for (int i = _diagram.Edges.Count - 1; i >= 0; i--)
        {
            var e = _diagram.Edges[i];
            var pts = Geo.EdgePoints(_diagram, e);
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
        var pts = HandlePositions(n.Bounds);
        double half = Px(HandleSize / 2 + 2);
        for (int i = 0; i < pts.Length; i++)
            if (Math.Abs(w.X - pts[i].X) <= half && Math.Abs(w.Y - pts[i].Y) <= half) return i;
        return -1;
    }

    private Point[] PortPositions(Node n)
    {
        var r = n.Bounds;
        double o = Px(PortOffset);
        return
        [
            new(r.Center.X, r.Top - o), new(r.Right + o, r.Center.Y),
            new(r.Center.X, r.Bottom + o), new(r.Left - o, r.Center.Y),
        ];
    }

    private IEnumerable<Node> NodesShowingPorts()
    {
        if (_hover is not null && _diagram.Nodes.Contains(_hover)) yield return _hover;
        if (_selected.Count == 1 && !ReferenceEquals(_selected.First(), _hover)) yield return _selected.First();
    }

    private Node? HitPort(Point w)
    {
        double r = Px(PortRadius + 3);
        foreach (var n in NodesShowingPorts())
            foreach (var p in PortPositions(n))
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
        if (_editing) CommitEdit();
        Focus();

        var point = e.GetCurrentPoint(this);
        var props = point.Properties;
        var s = point.Position;
        var w = ToWorld(s);
        _pressScreen = _lastScreen = s;
        _pressWorld = _currentWorld = w;
        _dragChanged = false;

        if (props.IsMiddleButtonPressed || props.IsRightButtonPressed || (props.IsLeftButtonPressed && _spaceDown))
        {
            _mode = DragMode.Pan;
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
        if (_selected.Count == 1 && _selectedEdge is null)
        {
            var n = _selected.First();
            int h = HitHandle(n, w);
            if (h >= 0)
            {
                _mode = DragMode.Resize;
                _resizeNode = n;
                _resizeHandle = h;
                _resizeStart = n.Bounds;
                _dragSnapshot = CaptureSnapshot();
                e.Pointer.Capture(this);
                return;
            }
        }

        // 2. Connection ports: drag out a new arrow.
        var portNode = HitPort(w);
        if (portNode is not null)
        {
            _mode = DragMode.Connect;
            _connectFrom = portNode;
            _connectTarget = null;
            Cursor = CrossCursor;
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }

        // 3. Nodes: select and start moving.
        var node = HitNode(w);
        if (node is not null)
        {
            if (shift)
            {
                if (!_selected.Remove(node)) _selected.Add(node);
                _selectedEdge = null;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (!_selected.Contains(node))
            {
                SelectOnly(node);
            }

            if (_selected.Contains(node))
            {
                _mode = DragMode.Move;
                _moveAnchor = node;
                _moveStart.Clear();
                foreach (var n in _selected) _moveStart[n] = new Point(n.X, n.Y);
                _dragSnapshot = CaptureSnapshot();
                e.Pointer.Capture(this);
            }
            InvalidateVisual();
            return;
        }

        // 4. Edges.
        var edge = HitEdge(w);
        if (edge is not null)
        {
            SelectEdge(edge);
            return;
        }

        // 5. Empty space: rubber-band selection.
        if (!shift) ClearSelection();
        _marqueeBase = shift ? _selected.ToList() : null;
        _mode = DragMode.Marquee;
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    private bool IsFromEditor(RoutedEventArgs e) =>
        e.Source is Visual v && (ReferenceEquals(v, _editor) || _editor.IsVisualAncestorOf(v));

    private void HandleDoubleClick(Point w)
    {
        _mode = DragMode.None;
        var node = HitNode(w);
        if (node is not null)
        {
            SelectOnly(node);
            BeginEdit(node);
            return;
        }
        var edge = HitEdge(w);
        if (edge is not null)
        {
            SelectEdge(edge);
            BeginEdit(edge);
            return;
        }
        var created = AddNode(NodeShape.Box, w);
        BeginEdit(created);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_mode == DragMode.None && IsFromEditor(e)) return;
        var s = e.GetPosition(this);
        var w = ToWorld(s);
        _currentWorld = w;

        switch (_mode)
        {
            case DragMode.Pan:
                _pan += s - _lastScreen;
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
                _connectTarget = HitNode(w, _connectFrom);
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
        _lastScreen = s;
    }

    private void UpdateHover(Point w)
    {
        var hover = HitNodeArea(w);
        if (!ReferenceEquals(hover, _hover))
        {
            _hover = hover;
            InvalidateVisual();
        }

        if (_spaceDown) { Cursor = HandCursor; return; }
        if (_selected.Count == 1 && _selectedEdge is null)
        {
            int h = HitHandle(_selected.First(), w);
            if (h >= 0) { Cursor = HandleCursor(h); return; }
        }
        if (HitPort(w) is not null) Cursor = CrossCursor;
        else if (HitNode(w) is not null) Cursor = MoveCursor;
        else if (HitEdge(w) is not null) Cursor = HandCursor;
        else Cursor = ArrowCursor;
    }

    private void MoveSelection(Point w)
    {
        if (_moveAnchor is null) return;
        var delta = w - _pressWorld;
        var anchorStart = _moveStart[_moveAnchor];
        // Snap the grabbed node; move everything else by the same amount.
        double dx = SnapValue(anchorStart.X + delta.X) - anchorStart.X;
        double dy = SnapValue(anchorStart.Y + delta.Y) - anchorStart.Y;
        foreach (var (n, start) in _moveStart)
        {
            n.X = start.X + dx;
            n.Y = start.Y + dy;
        }
        if (Math.Abs(dx) > 0 || Math.Abs(dy) > 0) _dragChanged = true;
        InvalidateVisual();
    }

    private void ResizeNode(Point w)
    {
        if (_resizeNode is null) return;
        var d = w - _pressWorld;
        var s = _resizeStart;
        double l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
        int h = _resizeHandle;

        if (h is 0 or 6 or 7) l = Math.Min(SnapValue(s.Left + d.X), r - MinNodeWidth);
        if (h is 2 or 3 or 4) r = Math.Max(SnapValue(s.Right + d.X), l + MinNodeWidth);
        if (h is 0 or 1 or 2) t = Math.Min(SnapValue(s.Top + d.Y), b - MinNodeHeight);
        if (h is 4 or 5 or 6) b = Math.Max(SnapValue(s.Bottom + d.Y), t + MinNodeHeight);

        _resizeNode.X = l;
        _resizeNode.Y = t;
        _resizeNode.Width = r - l;
        _resizeNode.Height = b - t;
        _dragChanged = true;
        InvalidateVisual();
    }

    private Rect MarqueeRect() => new(
        new Point(Math.Min(_pressWorld.X, _currentWorld.X), Math.Min(_pressWorld.Y, _currentWorld.Y)),
        new Point(Math.Max(_pressWorld.X, _currentWorld.X), Math.Max(_pressWorld.Y, _currentWorld.Y)));

    private void UpdateMarqueeSelection()
    {
        var rect = MarqueeRect();
        _selected.Clear();
        _selectedEdge = null;
        if (_marqueeBase is not null) foreach (var n in _marqueeBase) _selected.Add(n);
        foreach (var n in _diagram.Nodes)
            if (rect.Intersects(n.Bounds)) _selected.Add(n);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_mode == DragMode.None && IsFromEditor(e)) return;
        FinishDrag(e.GetPosition(this));
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_mode != DragMode.None) FinishDrag(_lastScreen);
    }

    private void FinishDrag(Point screen)
    {
        var mode = _mode;
        _mode = DragMode.None;
        switch (mode)
        {
            case DragMode.Move:
            case DragMode.Resize:
                if (_dragChanged && _dragSnapshot is not null)
                {
                    _undo.Push(_dragSnapshot);
                    DiagramChanged?.Invoke(this, EventArgs.Empty);
                }
                break;

            case DragMode.Connect:
                FinishConnect(screen);
                break;

            case DragMode.Marquee:
                _marqueeBase = null;
                SelectionChanged?.Invoke(this, EventArgs.Empty);
                break;
        }
        _dragSnapshot = null;
        _moveAnchor = null;
        _resizeNode = null;
        _moveStart.Clear();
        UpdateHover(ToWorld(screen));
        InvalidateVisual();
    }

    private void FinishConnect(Point screen)
    {
        var from = _connectFrom;
        var target = _connectTarget;
        _connectFrom = null;
        _connectTarget = null;
        if (from is null) return;

        if (target is not null && !ReferenceEquals(target, from))
        {
            var existing = _diagram.Edges.FirstOrDefault(x => x.From == from.Id && x.To == target.Id);
            if (existing is not null)
            {
                SelectEdge(existing);
                return;
            }
            Checkpoint();
            var edge = CreateEdge(from, target);
            SelectEdge(edge);
            NotifyChanged();
            return;
        }

        // Dropped on empty canvas: create a new box there and connect to it.
        if (target is null && Geo.Length(screen - _pressScreen) > 40 && HitNode(ToWorld(screen)) is null)
        {
            var created = AddNode(NodeShape.Box, ToWorld(screen)); // AddNode records the undo step
            CreateEdge(from, created);
            SelectOnly(created);
            NotifyChanged();
        }
    }

    private Edge CreateEdge(Node from, Node to)
    {
        var edge = new Edge { From = from.Id, To = to.Id };
        // Outgoing arrows from a decision are labeled Yes / No automatically.
        if (from.Shape == NodeShape.Decision)
        {
            var used = _diagram.Edges.Where(x => x.From == from.Id).Select(x => x.Label).ToHashSet();
            edge.Label = DecisionLabels.FirstOrDefault(l => !used.Contains(l)) ?? "";
        }
        _diagram.Edges.Add(edge);
        return edge;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_mode == DragMode.None && _hover is not null)
        {
            _hover = null;
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var mods = e.KeyModifiers;
        if (mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Meta))
        {
            ZoomAt(e.GetPosition(this), Math.Pow(1.1, e.Delta.Y));
        }
        else
        {
            var delta = e.Delta;
            if (mods.HasFlag(KeyModifiers.Shift) && Math.Abs(delta.X) < 1e-6) delta = new Vector(delta.Y, 0);
            _pan += delta * 40;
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

        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? GridSnap * 2 : (_snapToGrid ? GridSnap : 1);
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
                if (_mode == DragMode.Connect) { _mode = DragMode.None; _connectFrom = null; InvalidateVisual(); }
                else ClearSelection();
                e.Handled = true;
                break;
            case Key.Space:
                _spaceDown = true;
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
            _spaceDown = false;
            Cursor = ArrowCursor;
        }
    }

    private void Nudge(double dx, double dy)
    {
        if (_selected.Count == 0) return;
        Checkpoint();
        foreach (var n in _selected)
        {
            n.X += dx;
            n.Y += dy;
        }
        NotifyChanged();
    }

    // ------------------------------------------------------------------ inline text editor

    private double EditorFontSize() => Math.Clamp(DiagramRenderer.NodeFontSize * _zoom, 8, 48);

    private void BeginEdit(Node n)
    {
        CommitEdit();
        _editNode = n;
        _editEdge = null;
        ShowEditor(n.Text);
    }

    private void BeginEdit(Edge e)
    {
        CommitEdit();
        _editEdge = e;
        _editNode = null;
        ShowEditor(e.Label);
    }

    private void ShowEditor(string text)
    {
        _editing = true;
        _editor.Text = text;
        _editor.FontSize = EditorFontSize();
        _editor.IsVisible = true;
        InvalidateArrange();
        Dispatcher.UIThread.Post(() =>
        {
            _editor.Focus();
            _editor.SelectAll();
        }, DispatcherPriority.Input);
    }

    private Rect EditorRect()
    {
        if (_editNode is not null)
        {
            var r = ToScreen(_editNode.Bounds);
            double w = Math.Max(r.Width, 90), h = Math.Max(r.Height, 34);
            return new Rect(r.Center.X - w / 2, r.Center.Y - h / 2, w, h);
        }
        if (_editEdge is not null)
        {
            var pts = Geo.EdgePoints(_diagram, _editEdge);
            var mid = pts is null ? new Point() : ToScreen(Geo.Midpoint(pts));
            double w = Math.Max(120 * _zoom, 100), h = Math.Max(32 * _zoom, 32);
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
        if (!_editing) return;
        var text = _editor.Text ?? "";
        var node = _editNode;
        var edge = _editEdge;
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
        if (!_editing) return;
        HideEditor();
    }

    private void HideEditor()
    {
        _editing = false;
        _editNode = null;
        _editEdge = null;
        _editor.IsVisible = false;
        Focus();
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ layout & rendering

    protected override Size MeasureOverride(Size availableSize)
    {
        _surface.Measure(availableSize);
        _editor.Measure(Size.Infinity);
        return new Size();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _surface.Arrange(new Rect(finalSize));
        _editor.Arrange(_editing ? EditorRect() : new Rect());
        return finalSize;
    }

    /// <summary>Redraws the diagram surface.</summary>
    public new void InvalidateVisual() => _surface?.InvalidateVisual();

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
        if (_showGrid) DrawGrid(ctx);

        using (ctx.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_pan.X, _pan.Y)))
        {
            DiagramRenderer.Draw(ctx, _diagram, _selectedEdge);
            DrawOverlays(ctx);
        }
    }

    private void DrawGrid(DrawingContext ctx)
    {
        double step = GridDraw * _zoom;
        if (step < 6) return;
        double w = Bounds.Width, h = Bounds.Height;
        double startX = _pan.X % step; if (startX < 0) startX += step;
        double startY = _pan.Y % step; if (startY < 0) startY += step;
        long firstCol = (long)Math.Round((startX - _pan.X) / step);
        long firstRow = (long)Math.Round((startY - _pan.Y) / step);

        long i = firstCol;
        for (double x = startX; x < w; x += step, i++)
            ctx.DrawLine(i % 5 == 0 ? _gridMajorPen : _gridPen, new Point(x, 0), new Point(x, h));
        i = firstRow;
        for (double y = startY; y < h; y += step, i++)
            ctx.DrawLine(i % 5 == 0 ? _gridMajorPen : _gridPen, new Point(0, y), new Point(w, y));
    }

    private void DrawOverlays(DrawingContext ctx)
    {
        var selPen = new Pen(DiagramRenderer.AccentBrush, Px(2));

        foreach (var n in _selected)
            DiagramRenderer.DrawNodeShape(ctx, n, null, selPen);

        // Resize handles for a single selected node.
        if (_selected.Count == 1 && _selectedEdge is null && _mode != DragMode.Connect)
        {
            var handlePen = new Pen(DiagramRenderer.AccentBrush, Px(1.5));
            double hs = Px(HandleSize);
            foreach (var p in HandlePositions(_selected.First().Bounds))
                ctx.DrawRectangle(_handleFill, handlePen, new Rect(p.X - hs / 2, p.Y - hs / 2, hs, hs));
        }

        // Connection ports on the hovered / selected node.
        if (_mode is DragMode.None)
        {
            var portPen = new Pen(Brushes.White, Px(1.5));
            foreach (var n in NodesShowingPorts())
                foreach (var p in PortPositions(n))
                    ctx.DrawEllipse(DiagramRenderer.AccentBrush, portPen, p, Px(PortRadius), Px(PortRadius));
        }

        // Arrow being dragged out.
        if (_mode == DragMode.Connect && _connectFrom is not null)
        {
            Point end;
            if (_connectTarget is not null)
            {
                DiagramRenderer.DrawNodeShape(ctx, _connectTarget, null, new Pen(DiagramRenderer.AccentBrush, Px(3)));
                end = Geo.Boundary(_connectTarget, _connectFrom.Center - _connectTarget.Center);
            }
            else end = _currentWorld;

            var start = Geo.Boundary(_connectFrom, end - _connectFrom.Center);
            var dash = new Pen(DiagramRenderer.AccentBrush, 1.5, new DashStyle([4, 3], 0));
            DiagramRenderer.DrawArrow(ctx, [start, end], dash, DiagramRenderer.AccentBrush);
        }

        if (_mode == DragMode.Marquee)
        {
            var r = MarqueeRect();
            ctx.DrawRectangle(_marqueeFill, new Pen(DiagramRenderer.AccentBrush, Px(1)), r);
        }
    }
}
