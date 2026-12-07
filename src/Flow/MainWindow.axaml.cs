using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Flow.Dialogs;
using Flow.Model;

namespace Flow;

public partial class MainWindow : Window
{
    private static readonly FilePickerFileType FlowFileType = new("Flow diagram")
    {
        Patterns = ["*.flow"],
        AppleUniformTypeIdentifiers = ["public.json"],
        MimeTypes = ["application/json"],
    };

    private static readonly FilePickerFileType PngFileType = new("PNG image")
    {
        Patterns = ["*.png"],
        AppleUniformTypeIdentifiers = ["public.png"],
        MimeTypes = ["image/png"],
    };

    private static readonly (string Name, string Hex)[] FILL_COLORS =
    [
        ("White", "#FFFFFF"), ("Blue", "#DCEBFF"), ("Green", "#DDF5E3"), ("Yellow", "#FFF4CC"),
        ("Orange", "#FFE3CC"), ("Red", "#FFDCDC"), ("Purple", "#EDE1FF"), ("Gray", "#ECEEF1"),
    ];

    private const string DEFAULT_HINT =
        "Double-click the canvas to add a box. Drag a blue dot to draw an arrow. " +
        "Double-click a box or arrow to edit its text.";

    private readonly KeyModifiers CMD = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    private IStorageFile? file;
    private bool dirty;
    private bool closeConfirmed;
    private bool updatingPanel;
    private string? pendingTextSnapshot;

    public MainWindow() : this([]) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();

        Canvas.SelectionChanged += (_, _) => UpdatePanel();
        Canvas.DiagramChanged += (_, _) => { SetDirty(true); UpdateCommandState(); RefreshPanelValues(); };
        Canvas.ViewChanged += (_, _) => ZoomLabel.Content = $"{Canvas.Zoom * 100:0}%";

        NodeTextBox.GotFocus += (_, _) => pendingTextSnapshot = Canvas.CaptureSnapshot();
        NodeTextBox.TextChanged += OnNodeTextChanged;
        EdgeLabelBox.GotFocus += (_, _) => pendingTextSnapshot = Canvas.CaptureSnapshot();
        EdgeLabelBox.TextChanged += OnEdgeLabelChanged;
        NodeShapeBox.SelectionChanged += OnNodeShapeChanged;
        EdgeStyleBox.SelectionChanged += OnEdgeStyleChanged;
        BuildSwatches();
        SetGestures();

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

        StatusText.Text = DEFAULT_HINT + "  Scroll to pan; " +
                          (OperatingSystem.IsMacOS() ? "⌘" : "Ctrl") + "+scroll to zoom.";
        UpdatePanel();
        UpdateTitle();

        Opened += async (_, _) =>
        {
            if (args.Length > 0 && File.Exists(args[0])) await OpenPathAsync(args[0]);
            else Canvas.Focus();
        };
    }

    // ------------------------------------------------------------------ title / state

    private string DocumentName => file?.Name ?? "Untitled";

    private void SetDirty(bool dirty)
    {
        if (this.dirty == dirty) return;
        this.dirty = dirty;
        UpdateTitle();
    }

    private void UpdateTitle() => Title = $"{DocumentName}{(dirty ? " •" : "")} — Flow";

    private void UpdateCommandState()
    {
        UndoButton.IsEnabled = MenuUndo.IsEnabled = Canvas.CanUndo;
        RedoButton.IsEnabled = MenuRedo.IsEnabled = Canvas.CanRedo;
        DeleteButton.IsEnabled = MenuDelete.IsEnabled = Canvas.HasSelection;
        MenuDuplicate.IsEnabled = Canvas.SelectedNodes.Count > 0;
        MenuEditText.IsEnabled = Canvas.SelectedEdge is not null || Canvas.SelectedNodes.Count == 1;
    }

    private void SetGestures()
    {
        MenuNew.InputGesture = new KeyGesture(Key.N, CMD);
        MenuOpen.InputGesture = new KeyGesture(Key.O, CMD);
        MenuSave.InputGesture = new KeyGesture(Key.S, CMD);
        MenuSaveAs.InputGesture = new KeyGesture(Key.S, CMD | KeyModifiers.Shift);
        MenuExport.InputGesture = new KeyGesture(Key.E, CMD);
        MenuUndo.InputGesture = new KeyGesture(Key.Z, CMD);
        MenuRedo.InputGesture = OperatingSystem.IsMacOS()
            ? new KeyGesture(Key.Z, CMD | KeyModifiers.Shift)
            : new KeyGesture(Key.Y, CMD);
        MenuEditText.InputGesture = new KeyGesture(Key.F2);
        MenuDuplicate.InputGesture = new KeyGesture(Key.D, CMD);
        MenuDelete.InputGesture = new KeyGesture(Key.Delete);
        MenuSelectAll.InputGesture = new KeyGesture(Key.A, CMD);
        MenuAddBox.InputGesture = new KeyGesture(Key.B);
        MenuAddTerminal.InputGesture = new KeyGesture(Key.T);
        MenuAddDecision.InputGesture = new KeyGesture(Key.D);
        MenuAddCircle.InputGesture = new KeyGesture(Key.C);
        MenuZoomIn.InputGesture = new KeyGesture(Key.OemPlus, CMD);
        MenuZoomOut.InputGesture = new KeyGesture(Key.OemMinus, CMD);
        MenuActualSize.InputGesture = new KeyGesture(Key.D0, CMD);
        MenuFit.InputGesture = new KeyGesture(Key.D1, CMD);
    }

    // ------------------------------------------------------------------ keyboard shortcuts

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        bool cmd = e.KeyModifiers.HasFlag(CMD);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool inText = FocusManager?.GetFocusedElement() is TextBox;

        // Document commands work everywhere, even while typing.
        if (cmd)
        {
            switch (e.Key)
            {
                case Key.N: e.Handled = true; OnNew(this, e); return;
                case Key.O: e.Handled = true; OnOpen(this, e); return;
                case Key.S when shift: e.Handled = true; OnSaveAs(this, e); return;
                case Key.S: e.Handled = true; OnSave(this, e); return;
                case Key.E: e.Handled = true; OnExportPng(this, e); return;
            }
        }
        if (inText) return; // let text boxes handle their own editing keys

        if (cmd)
        {
            switch (e.Key)
            {
                case Key.Z when shift: Canvas.Redo(); break;
                case Key.Z: Canvas.Undo(); break;
                case Key.Y: Canvas.Redo(); break;
                case Key.D: Canvas.Duplicate(); break;
                case Key.A: Canvas.SelectAll(); break;
                case Key.OemPlus or Key.Add: Canvas.ZoomIn(); break;
                case Key.OemMinus or Key.Subtract: Canvas.ZoomOut(); break;
                case Key.D0 or Key.NumPad0: Canvas.ActualSize(); break;
                case Key.D1 or Key.NumPad1: Canvas.FitToContent(); break;
                default: return;
            }
            UpdateCommandState();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None)
        {
            NodeShape? shape = e.Key switch
            {
                Key.B => NodeShape.Box,
                Key.T => NodeShape.Rounded,
                Key.D => NodeShape.Decision,
                Key.C => NodeShape.Ellipse,
                _ => null,
            };
            if (shape is not null)
            {
                Canvas.AddNode(shape.Value);
                Canvas.Focus();
                e.Handled = true;
            }
        }
    }

    // ------------------------------------------------------------------ properties panel

    private void BuildSwatches()
    {
        foreach ((string name, string hex) in FILL_COLORS)
        {
            Button swatch = new Button
            {
                Width = 26, Height = 26, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(0),
                Background = new SolidColorBrush(Color.Parse(hex)),
                BorderBrush = new SolidColorBrush(Color.Parse("#9AA1AC")),
                BorderThickness = new Thickness(1),
                Tag = hex,
            };
            ToolTip.SetTip(swatch, name);
            swatch.Click += (_, _) =>
            {
                if (Canvas.SelectedNodes.Count == 0) return;
                Canvas.Checkpoint();
                foreach (Node n in Canvas.SelectedNodes) n.Fill = hex;
                Canvas.NotifyChanged();
            };
            FillSwatches.Children.Add(swatch);
        }
    }

    private void UpdatePanel()
    {
        updatingPanel = true;
        try
        {
            IReadOnlyCollection<Node> nodes = Canvas.SelectedNodes;
            Edge? edge = Canvas.SelectedEdge;
            NodePanel.IsVisible = nodes.Count > 0;
            EdgePanel.IsVisible = edge is not null;

            if (nodes.Count == 1)
            {
                Node n = nodes.First();
                PropTitle.Text = ShapeName(n.Shape);
                NodeTextBox.IsEnabled = true;
                NodeTextBox.Text = n.Text;
                NodeShapeBox.SelectedIndex = (int)n.Shape;
                HintText.Text = "Drag the blue dots to connect. Drag the square handles to resize. " +
                                "Release an arrow on empty canvas to create a connected box.";
            }
            else if (nodes.Count > 1)
            {
                PropTitle.Text = $"{nodes.Count} shapes";
                NodeTextBox.IsEnabled = false;
                NodeTextBox.Text = "";
                List<NodeShape> shapes = nodes.Select(n => n.Shape).Distinct().ToList();
                NodeShapeBox.SelectedIndex = shapes.Count == 1 ? (int)shapes[0] : -1;
                HintText.Text = "Drag any selected shape to move them all. Shape and fill apply to every selected shape.";
            }
            else if (edge is not null)
            {
                PropTitle.Text = "Arrow";
                EdgeLabelBox.Text = edge.Label;
                EdgeStyleBox.SelectedIndex = (int)edge.Style;
                HintText.Text = "Arrows stay attached when you move or resize shapes. " +
                                "Arrows leaving a Decision are labeled Yes / No automatically.";
            }
            else
            {
                PropTitle.Text = "Nothing selected";
                HintText.Text = DEFAULT_HINT + " Drag on empty canvas to select several shapes. " +
                                "Right-drag, middle-drag or Space+drag to pan.";
            }
        }
        finally
        {
            updatingPanel = false;
        }
        UpdateCommandState();
    }

    /// <summary>Refreshes panel values after an edit on the canvas without stealing focus from the panel.</summary>
    private void RefreshPanelValues()
    {
        if (NodeTextBox.IsFocused || EdgeLabelBox.IsFocused) return;
        UpdatePanel();
    }

    private static string ShapeName(NodeShape s) => s switch
    {
        NodeShape.Rounded => "Start / End",
        NodeShape.Decision => "Decision",
        NodeShape.Ellipse => "Circle",
        _ => "Box",
    };

    private void TakePendingTextSnapshot()
    {
        if (pendingTextSnapshot is null) return;
        Canvas.PushUndo(pendingTextSnapshot);
        pendingTextSnapshot = null;
    }

    private void OnNodeTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (updatingPanel || Canvas.SelectedNodes.Count != 1) return;
        Node node = Canvas.SelectedNodes.First();
        string text = NodeTextBox.Text ?? "";
        if (node.Text == text) return;
        TakePendingTextSnapshot();
        node.Text = text;
        Canvas.NotifyChanged();
    }

    private void OnEdgeLabelChanged(object? sender, TextChangedEventArgs e)
    {
        if (updatingPanel || Canvas.SelectedEdge is not { } edge) return;
        string text = EdgeLabelBox.Text ?? "";
        if (edge.Label == text) return;
        TakePendingTextSnapshot();
        edge.Label = text;
        Canvas.NotifyChanged();
    }

    private void OnNodeShapeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (updatingPanel || NodeShapeBox.SelectedIndex < 0 || Canvas.SelectedNodes.Count == 0) return;
        NodeShape shape = (NodeShape)NodeShapeBox.SelectedIndex;
        if (Canvas.SelectedNodes.All(n => n.Shape == shape)) return;
        Canvas.Checkpoint();
        foreach (Node n in Canvas.SelectedNodes) n.Shape = shape;
        Canvas.NotifyChanged();
        UpdatePanel();
    }

    private void OnEdgeStyleChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (updatingPanel || EdgeStyleBox.SelectedIndex < 0 || Canvas.SelectedEdge is not { } edge) return;
        EdgeStyle style = (EdgeStyle)EdgeStyleBox.SelectedIndex;
        if (edge.Style == style) return;
        Canvas.Checkpoint();
        edge.Style = style;
        Canvas.NotifyChanged();
    }

    private void SetEdgeLabel(string label)
    {
        if (Canvas.SelectedEdge is not { } edge || edge.Label == label) return;
        Canvas.Checkpoint();
        edge.Label = label;
        Canvas.NotifyChanged();
        UpdatePanel();
    }

    private void OnLabelYes(object? sender, RoutedEventArgs e) => SetEdgeLabel("Yes");
    private void OnLabelNo(object? sender, RoutedEventArgs e) => SetEdgeLabel("No");
    private void OnLabelClear(object? sender, RoutedEventArgs e) => SetEdgeLabel("");
    private void OnReverseEdge(object? sender, RoutedEventArgs e) => Canvas.ReverseSelectedEdge();

    // ------------------------------------------------------------------ menu / toolbar commands

    private void AddShape(NodeShape shape)
    {
        Canvas.AddNode(shape);
        Canvas.Focus();
    }

    private void OnAddBox(object? sender, RoutedEventArgs e) => AddShape(NodeShape.Box);
    private void OnAddTerminal(object? sender, RoutedEventArgs e) => AddShape(NodeShape.Rounded);
    private void OnAddDecision(object? sender, RoutedEventArgs e) => AddShape(NodeShape.Decision);
    private void OnAddCircle(object? sender, RoutedEventArgs e) => AddShape(NodeShape.Ellipse);

    private void OnUndo(object? sender, RoutedEventArgs e) { Canvas.Undo(); UpdateCommandState(); }
    private void OnRedo(object? sender, RoutedEventArgs e) { Canvas.Redo(); UpdateCommandState(); }
    private void OnDelete(object? sender, RoutedEventArgs e) => Canvas.DeleteSelection();
    private void OnDuplicate(object? sender, RoutedEventArgs e) => Canvas.Duplicate();
    private void OnSelectAll(object? sender, RoutedEventArgs e) => Canvas.SelectAll();
    private void OnEditText(object? sender, RoutedEventArgs e) => Canvas.BeginEditSelected();
    private void OnBringToFront(object? sender, RoutedEventArgs e) => Canvas.BringToFront();
    private void OnSendToBack(object? sender, RoutedEventArgs e) => Canvas.SendToBack();

    private void OnZoomIn(object? sender, RoutedEventArgs e) => Canvas.ZoomIn();
    private void OnZoomOut(object? sender, RoutedEventArgs e) => Canvas.ZoomOut();
    private void OnActualSize(object? sender, RoutedEventArgs e) => Canvas.ActualSize();
    private void OnFit(object? sender, RoutedEventArgs e) => Canvas.FitToContent();
    private void OnToggleGrid(object? sender, RoutedEventArgs e) => Canvas.ShowGrid = MenuShowGrid.IsChecked;
    private void OnToggleSnap(object? sender, RoutedEventArgs e) => Canvas.SnapToGrid = MenuSnap.IsChecked;

    private async void OnHelp(object? sender, RoutedEventArgs e)
    {
        string c = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl";
        string text =
            "MOUSE\n" +
            "  Double-click canvas\tAdd a box\n" +
            "  Double-click shape/arrow\tEdit its text\n" +
            "  Drag a blue dot\tDraw an arrow to another shape\n" +
            "  Drop arrow on empty canvas\tCreate a connected box\n" +
            "  Drag square handles\tResize\n" +
            "  Shift+click\tAdd to selection\n" +
            "  Drag empty canvas\tSelect area\n" +
            "  Right/middle drag, Space+drag\tPan\n" +
            $"  Scroll / {c}+scroll\tPan / zoom\n\n" +
            "KEYBOARD\n" +
            "  B  T  D  C\tAdd box, start/end, decision, circle\n" +
            "  Enter or F2\tEdit text (Shift+Enter = new line)\n" +
            "  Delete / Backspace\tDelete selection\n" +
            "  Arrow keys\tNudge (Shift = farther)\n" +
            $"  {c}+Z / {c}+Shift+Z\tUndo / redo\n" +
            $"  {c}+D  {c}+A\tDuplicate, select all\n" +
            $"  {c}+N  {c}+O  {c}+S\tNew, open, save\n" +
            $"  {c}+E\tExport PNG\n" +
            $"  {c}+ +/-/0/1\tZoom in/out, 100%, fit";
        await MessageDialog.ShowInfoAsync(this, "Keyboard & Mouse", text);
    }

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------------ files

    private async void OnNew(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardAsync()) return;
        file = null;
        Canvas.LoadDiagram(new Diagram());
        SetDirty(false);
        UpdateTitle();
        UpdateCommandState();
    }

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDiscardAsync()) return;
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open diagram",
            AllowMultiple = false,
            FileTypeFilter = [FlowFileType, FilePickerFileTypes.All],
        });
        if (files.Count == 0) return;
        await OpenFileAsync(files[0]);
    }

    private async Task OpenPathAsync(string path)
    {
        IStorageFile? file = await StorageProvider.TryGetFileFromPathAsync(Path.GetFullPath(path));
        if (file is not null) await OpenFileAsync(file);
    }

    private async Task OpenFileAsync(IStorageFile file)
    {
        try
        {
            await using Stream stream = await file.OpenReadAsync();
            Diagram diagram = await Diagram.LoadAsync(stream);
            this.file = file;
            Canvas.LoadDiagram(diagram);
            SetDirty(false);
            UpdateTitle();
            UpdateCommandState();
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowInfoAsync(this, "Could not open file", $"{file.Name}\n\n{ex.Message}");
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e) => await SaveAsync(saveAs: false);
    private async void OnSaveAs(object? sender, RoutedEventArgs e) => await SaveAsync(saveAs: true);

    private async Task<bool> SaveAsync(bool saveAs)
    {
        IStorageFile? file = this.file;
        if (file is null || saveAs)
        {
            file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save diagram",
                SuggestedFileName = this.file?.Name ?? "Untitled.flow",
                DefaultExtension = "flow",
                FileTypeChoices = [FlowFileType],
                ShowOverwritePrompt = true,
            });
            if (file is null) return false;
        }
        try
        {
            await using (Stream stream = await file.OpenWriteAsync())
                await Canvas.Diagram.SaveAsync(stream);
            this.file = file;
            SetDirty(false);
            UpdateTitle();
            return true;
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowInfoAsync(this, "Could not save file", $"{file.Name}\n\n{ex.Message}");
            return false;
        }
    }

    private async void OnExportPng(object? sender, RoutedEventArgs e)
    {
        if (Canvas.Diagram.Nodes.Count == 0)
        {
            await MessageDialog.ShowInfoAsync(this, "Export PNG", "The diagram is empty.");
            return;
        }
        string baseName = Path.GetFileNameWithoutExtension(this.file?.Name ?? "Untitled");
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export PNG",
            SuggestedFileName = baseName + ".png",
            DefaultExtension = "png",
            FileTypeChoices = [PngFileType],
            ShowOverwritePrompt = true,
        });
        if (file is null) return;
        try
        {
            await using Stream stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            Canvas.ExportPng(stream);
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowInfoAsync(this, "Could not export", ex.Message);
        }
    }

    /// <summary>Asks to save unsaved changes. Returns false if the user cancels.</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!dirty) return true;
        SaveChoice choice = await MessageDialog.AskSaveAsync(this, DocumentName);
        return choice switch
        {
            SaveChoice.Save => await SaveAsync(saveAs: false),
            SaveChoice.DontSave => true,
            _ => false,
        };
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (closeConfirmed || !dirty) return;
        e.Cancel = true;
        if (await ConfirmDiscardAsync())
        {
            closeConfirmed = true;
            Close();
        }
    }
}
