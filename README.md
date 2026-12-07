# Flow

A small cross-platform desktop app for drawing box-and-arrow diagrams and flowcharts.
It is written in C# on .NET 10 and runs on Windows, macOS and Linux.

## Features

- **Shapes:** Box (process), Start / End (pill), Decision (diamond), Circle. Each shape has editable text and a fill color.
- **Arrows** connect shapes and stay attached when you move or resize a shape. You can draw them straight or elbow (right-angle) routed.
- **Decisions:** arrows can carry labels. Arrows that leave a Decision shape get the labels **Yes** and **No** automatically.
- Drag to move, drag the square handles to resize, and drag on empty canvas to select several shapes.
- Drop an arrow on empty canvas to create a new box that is already connected.
- Undo and redo, duplicate, bring to front and send to back, snap to grid.
- Pan and zoom. Fit to diagram.
- Save and open `.flow` files (readable JSON). Export to PNG.

## Using it

| Action | How |
|---|---|
| Add a box | Double-click the canvas, use the toolbar, or press **B** / **T** / **D** / **C** |
| Connect two shapes | Hover a shape, then drag one of its blue dots onto another shape |
| Edit text | Double-click a shape or arrow (or press **Enter** / **F2**). **Shift+Enter** adds a new line |
| Resize | Select a shape and drag a square handle |
| Pan | Scroll, right-drag, middle-drag, or hold **Space** and drag |
| Zoom | **Ctrl** (Windows/Linux) or **⌘** (macOS) + scroll, or + / − in the toolbar |
| Delete | **Delete** or **Backspace** |

**Help → Keyboard & Mouse** lists every shortcut.

## Build and run

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet run --project src/Flow
dotnet run --project src/Flow -- samples/login-flow.flow   # open a file at startup
```

## Install on macOS

```bash
scripts/install-mac.sh              # builds Flow.app and installs it in /Applications
scripts/install-mac.sh --user       # installs in ~/Applications instead
scripts/install-mac.sh --uninstall  # removes Flow.app
```

The script builds a self-contained app for this Mac's CPU (Apple silicon or Intel) and wraps it in a `Flow.app` bundle.
It ad-hoc signs the bundle and registers it so Flow appears in Spotlight and Launchpad.
Run the script again to update an existing install.

## Publish a standalone app

`scripts/build.sh` builds a self-contained single-file app for this machine. `scripts/build.sh windows` (or `linux`, `macos`) builds for another platform. The output goes to `build/<runtime>`.

You can also run `dotnet publish` directly:

Each command below builds a self-contained app. The machine that runs it does not need .NET installed.

```bash
dotnet publish src/Flow -c Release -r win-x64     --self-contained -o publish/win-x64
dotnet publish src/Flow -c Release -r osx-arm64   --self-contained -o publish/osx-arm64   # Apple silicon
dotnet publish src/Flow -c Release -r osx-x64     --self-contained -o publish/osx-x64     # Intel Mac
dotnet publish src/Flow -c Release -r linux-x64   --self-contained -o publish/linux-x64
```

On Linux, the app needs X11 (or XWayland) and fontconfig. Most desktop distributions already include both.

## Dependencies

The only non-Microsoft packages are from the **Avalonia UI** framework: `Avalonia`, `Avalonia.Desktop` and `Avalonia.Themes.Fluent`.
Avalonia is used because Microsoft's own cross-platform UI framework, .NET MAUI, does not support Linux.
Avalonia renders with SkiaSharp, which Microsoft maintains.
Everything else uses the .NET base library, for example `System.Text.Json` for files.

## Project layout

```
src/Flow/
  Model/Diagram.cs            Node, Edge, Diagram + JSON load/save
  Model/Geometry.cs           Edge routing, shape-boundary clipping, hit-test math
  Model/UndoStack.cs          Snapshot-based undo/redo
  Controls/DiagramView.cs     The interactive canvas (mouse, keyboard, inline editor, zoom)
  Controls/DiagramRenderer.cs Drawing code shared by the canvas and PNG export
  Dialogs/MessageDialog.cs    Save-changes and info dialogs
  MainWindow.axaml(.cs)       Menu, toolbar, properties panel, file commands
  Assets/                     App icons (flow.icns, flow.ico, flow-256.png)
samples/login-flow.flow       Example diagram
scripts/                      build.sh, install-mac.sh, make-icons.sh
tools/IconGen/                Draws the app icon in code (run scripts/make-icons.sh after changing it)
```
