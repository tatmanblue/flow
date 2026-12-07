// Draws the Flow app icon at every size and writes PNGs, a Windows .ico and a macOS .iconset.
//   dotnet run --project tools/IconGen -- <output folder>
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;

string outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "icons");
Directory.CreateDirectory(outDir);

AppBuilder.Configure<Application>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

byte[] Render(int size)
{
    using RenderTargetBitmap bmp = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
    using (DrawingContext ctx = bmp.CreateDrawingContext())
    using (ctx.PushTransform(Matrix.CreateScale(size / 1024.0, size / 1024.0)))
        DrawIcon(ctx);
    using MemoryStream ms = new MemoryStream();
    bmp.Save(ms, PngBitmapEncoderOptions.Default);
    return ms.ToArray();
}

// Designed on a 1024 x 1024 canvas using Apple's icon grid (824 px tile with a 100 px margin).
static void DrawIcon(DrawingContext ctx)
{
    Rect tile = new Rect(100, 100, 824, 824);
    const double RADIUS = 185;

    // Soft drop shadow under the tile.
    for (int i = 0; i < 6; i++)
    {
        SolidColorBrush shadow = new SolidColorBrush(Color.FromArgb(10, 20, 20, 60));
        ctx.DrawRectangle(shadow, null, tile.Translate(new Vector(0, 6 + i * 2)).Inflate(i * 2), RADIUS + i * 2, RADIUS + i * 2);
    }

    LinearGradientBrush background = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#4C8DFF"), 0),
            new GradientStop(Color.Parse("#5B4FE0"), 1),
        },
    };
    ctx.DrawRectangle(background, null, tile, RADIUS, RADIUS);

    // Subtle top highlight for depth.
    LinearGradientBrush highlight = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0.5, 0.55, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.FromArgb(46, 255, 255, 255), 0),
            new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
        },
    };
    ctx.DrawRectangle(highlight, null, tile, RADIUS, RADIUS);

    SolidColorBrush white = new SolidColorBrush(Colors.White);
    SolidColorBrush accent = new SolidColorBrush(Color.Parse("#FFC94D"));
    SolidColorBrush shapeShadow = new SolidColorBrush(Color.FromArgb(40, 16, 16, 64));

    // Box (process step).
    Rect box = new Rect(292, 236, 440, 156);
    ctx.DrawRectangle(shapeShadow, null, box.Translate(new Vector(0, 10)), 46, 46);
    ctx.DrawRectangle(white, null, box, 46, 46);

    // Arrow from the box down to the diamond.
    Pen linePen = new Pen(white, 30, lineCap: PenLineCap.Round);
    ctx.DrawLine(linePen, new Point(512, 392), new Point(512, 448));
    ctx.DrawGeometry(white, null, Polygon(new(512, 516), new(462, 444), new(562, 444)));

    // Diamond (decision).
    Point c = new Point(512, 664);
    const double HW = 186, HH = 132;
    StreamGeometry diamond = RoundedDiamond(c, HW, HH, 30);
    using (ctx.PushTransform(Matrix.CreateTranslation(0, 10)))
        ctx.DrawGeometry(shapeShadow, null, diamond);
    ctx.DrawGeometry(accent, null, diamond);
}

static StreamGeometry Polygon(params Point[] pts)
{
    StreamGeometry g = new StreamGeometry();
    using StreamGeometryContext c = g.Open();
    c.BeginFigure(pts[0], true);
    foreach (Point p in pts.Skip(1)) c.LineTo(p);
    c.EndFigure(true);
    return g;
}

// A diamond with rounded corners: each corner is cut back by r and joined with a quadratic curve.
static StreamGeometry RoundedDiamond(Point c, double hw, double hh, double r)
{
    Point[] v = [new(c.X, c.Y - hh), new(c.X + hw, c.Y), new(c.X, c.Y + hh), new(c.X - hw, c.Y)];
    Point Toward(Point from, Point to)
    {
        Vector d = to - from;
        double len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
        return from + d * (r / len);
    }
    StreamGeometry g = new StreamGeometry();
    using StreamGeometryContext ctx = g.Open();
    for (int i = 0; i < 4; i++)
    {
        Point prev = v[(i + 3) % 4];
        Point cur = v[i];
        Point next = v[(i + 1) % 4];
        Point a = Toward(cur, prev);
        Point b = Toward(cur, next);
        if (i == 0) ctx.BeginFigure(a, true); else ctx.LineTo(a);
        ctx.QuadraticBezierTo(cur, b);
    }
    ctx.EndFigure(true);
    return g;
}

// PNGs used by the app (window icon) and for previews.
Dictionary<int, byte[]> cache = new Dictionary<int, byte[]>();
byte[] Png(int size) => cache.TryGetValue(size, out byte[]? b) ? b : cache[size] = Render(size);

File.WriteAllBytes(Path.Combine(outDir, "flow-256.png"), Png(256));
File.WriteAllBytes(Path.Combine(outDir, "flow-1024.png"), Png(1024));

// Windows .ico with embedded PNG images.
int[] icoSizes = [16, 24, 32, 48, 64, 128, 256];
using (FileStream fs = File.Create(Path.Combine(outDir, "flow.ico")))
using (BinaryWriter w = new BinaryWriter(fs))
{
    w.Write((short)0); w.Write((short)1); w.Write((short)icoSizes.Length);
    int offset = 6 + 16 * icoSizes.Length;
    foreach (int s in icoSizes)
    {
        byte[] data = Png(s);
        w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
        w.Write((byte)0); w.Write((byte)0);
        w.Write((short)1); w.Write((short)32);
        w.Write(data.Length); w.Write(offset);
        offset += data.Length;
    }
    foreach (int s in icoSizes) w.Write(Png(s));
}

// macOS .iconset folder (turned into flow.icns by iconutil).
string iconset = Path.Combine(outDir, "flow.iconset");
Directory.CreateDirectory(iconset);
foreach (int s in new[] { 16, 32, 128, 256, 512 })
{
    File.WriteAllBytes(Path.Combine(iconset, $"icon_{s}x{s}.png"), Png(s));
    File.WriteAllBytes(Path.Combine(iconset, $"icon_{s}x{s}@2x.png"), Png(s * 2));
}

Console.WriteLine($"Icons written to {outDir}");
