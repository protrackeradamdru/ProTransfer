using System.Drawing.Drawing2D;

namespace ProTransfer;

/// <summary>ProTransfer's own button pictures, drawn in code on a 32 x 32 grid.</summary>
static class Pictures
{
    static readonly Color Blue = Theme.Blue;
    static readonly Color Green = Theme.Green;
    static readonly Color Grey = Color.FromArgb(122, 132, 148); // reads on both light and dark
    static readonly Color Red = Color.FromArgb(205, 45, 45);
    static readonly Color Amber = Color.FromArgb(232, 160, 30);

    static Bitmap Draw(int size, Action<Graphics> paint)
    {
        var bitmap = new Bitmap(size, size);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.ScaleTransform(size / 32f, size / 32f);
        paint(g);
        return bitmap;
    }

    static Pen Line(Color colour, float width) =>
        new(colour, width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };

    static void Fill(Graphics g, Color colour, params PointF[] points)
    {
        using var brush = new SolidBrush(colour);
        g.FillPolygon(brush, points);
    }

    static void Box(Graphics g, Color colour, float x, float y, float w, float h)
    {
        using var brush = new SolidBrush(colour);
        g.FillRectangle(brush, x, y, w, h);
    }

    static void Server(Graphics g, float x, float y)
    {
        for (var i = 0; i < 3; i++)
        {
            Box(g, Grey, x, y + i * 7, 18, 5.5f);
            Box(g, Color.FromArgb(150, 225, 110), x + 13, y + i * 7 + 1.8f, 2.6f, 2);
        }
    }

    public static Bitmap Connect(int s) => Draw(s, g =>
    {
        Server(g, 3, 3);
        using var pen = Line(Green, 3.2f);
        g.DrawLine(pen, 17, 27, 29, 27);
        g.DrawLine(pen, 24.5f, 22.5f, 29, 27);
        g.DrawLine(pen, 24.5f, 31f, 29, 27);
    });

    public static Bitmap Disconnect(int s) => Draw(s, g =>
    {
        Server(g, 3, 3);
        using var brush = new SolidBrush(Red);
        g.FillEllipse(brush, 16, 16, 15, 15);
        using var pen = Line(Color.White, 2.4f);
        g.DrawLine(pen, 20.5f, 20.5f, 26.5f, 26.5f);
        g.DrawLine(pen, 26.5f, 20.5f, 20.5f, 26.5f);
    });

    public static Bitmap Stop(int s) => Draw(s, g =>
    {
        using var pen = Line(Red, 5.5f);
        g.DrawLine(pen, 7, 7, 25, 25);
        g.DrawLine(pen, 25, 7, 7, 25);
    });

    public static Bitmap Pause(int s) => Draw(s, g =>
    {
        Box(g, Amber, 8.5f, 7, 5.5f, 18);
        Box(g, Amber, 18, 7, 5.5f, 18);
    });

    public static Bitmap Play(int s) => Draw(s, g => Fill(g, Green, new(9, 6), new(26, 16), new(9, 26)));

    public static Bitmap Transfer(int s) => Draw(s, g =>
    {
        Fill(g, Green, new(10, 3), new(18, 12), new(13, 12), new(13, 27), new(7, 27), new(7, 12), new(2, 12));
        Fill(g, Blue, new(22, 29), new(14, 20), new(19, 20), new(19, 5), new(25, 5), new(25, 20), new(30, 20));
    });

    public static Bitmap Refresh(int s) => Draw(s, g =>
    {
        using var pen = new Pen(Blue, 3.6f);
        g.DrawArc(pen, 6, 6, 20, 20, 195, 125);
        g.DrawArc(pen, 6, 6, 20, 20, 15, 125);
        Fill(g, Blue, new(28, 4), new(27.5f, 15), new(18, 11));
        Fill(g, Blue, new(4, 28), new(4.5f, 17), new(14, 21));
    });

    public static Bitmap House(int s) => Draw(s, g =>
    {
        Box(g, Color.FromArgb(250, 226, 170), 7, 15, 18, 13);
        Fill(g, Color.FromArgb(190, 85, 50), new(16, 3), new(30, 17), new(2, 17));
        Box(g, Color.FromArgb(120, 75, 45), 13.5f, 19.5f, 5.5f, 8.5f);
    });

    public static Bitmap Globe(int s) => Draw(s, g =>
    {
        using var sea = new SolidBrush(Color.FromArgb(90, 165, 225));
        g.FillEllipse(sea, 4, 4, 24, 24);
        using var pen = new Pen(Color.White, 1.5f);
        g.DrawEllipse(pen, 10.5f, 4, 11, 24);
        g.DrawLine(pen, 4, 16, 28, 16);
        g.DrawArc(pen, 4, -5, 24, 16, 25, 130);
        g.DrawArc(pen, 4, 21, 24, 16, 205, 130);
        using var edge = new Pen(Blue, 2);
        g.DrawEllipse(edge, 4, 4, 24, 24);
    });

    public static Bitmap Tree(int s) => Draw(s, g =>
    {
        using var pen = new Pen(Grey, 2);
        g.DrawLines(pen, [new PointF(8, 10), new PointF(8, 25), new PointF(18, 25)]);
        g.DrawLine(pen, 8, 15, 18, 15);
        Box(g, Blue, 3, 3, 10, 8);
        Box(g, Blue, 18, 11, 11, 8);
        Box(g, Blue, 18, 21, 11, 8);
    });

    public static Bitmap Star(int s) => Draw(s, g =>
    {
        var points = Enumerable.Range(0, 10).Select(i =>
        {
            var radius = i % 2 == 0 ? 14 : 6;
            var angle = Math.PI * (i / 5.0 - 0.5);
            return new PointF((float)(16 + radius * Math.Cos(angle)), (float)(17 + radius * Math.Sin(angle)));
        }).ToArray();
        Fill(g, Amber, points);
    });

    /// <summary>A page with a green cross: put this in Site Manager.</summary>
    public static Bitmap AddToSites(int s) => Draw(s, g =>
    {
        Page(g);
        using var pen = Line(Green, 4);
        g.DrawLine(pen, 21, 15, 21, 27);
        g.DrawLine(pen, 15, 21, 27, 21);
    });

    /// <summary>A page with a red cross: take this out of the history.</summary>
    public static Bitmap RemoveFromHistory(int s) => Draw(s, g =>
    {
        Page(g);
        using var pen = Line(Red, 3.5f);
        g.DrawLine(pen, 16, 16, 26, 26);
        g.DrawLine(pen, 26, 16, 16, 26);
    });

    static void Page(Graphics g)
    {
        using var edge = new Pen(Grey, 2);
        Box(g, Color.White, 5, 3, 20, 26);
        g.DrawRectangle(edge, 5, 3, 20, 26);
        using var lines = new Pen(Color.FromArgb(160, 170, 180), 1.6f);
        for (var y = 9; y <= 15; y += 3) g.DrawLine(lines, 9, y, 21, y);
    }

    public static Bitmap Up(int s) => Draw(s, g =>
        Fill(g, Green, new(16, 3), new(28, 16), new(20.5f, 16), new(20.5f, 29), new(11.5f, 29), new(11.5f, 16), new(4, 16)));

    public static Bitmap ParentFolder(int s) => Draw(s, g =>
    {
        Fill(g, Blue, new(14, 2), new(24, 13), new(17, 13), new(17, 24), new(28, 24), new(28, 29), new(11, 29), new(11, 13), new(4, 13));
    });

    public static Bitmap Monitor(int s) => Draw(s, g =>
    {
        Box(g, Grey, 2, 4, 28, 20);
        Box(g, Color.FromArgb(110, 180, 235), 4.5f, 6.5f, 23, 15);
        Box(g, Grey, 13, 24, 6, 3);
        Box(g, Grey, 8, 26.5f, 16, 2.5f);
    });

    public static Bitmap Magnifier(int s) => Draw(s, g =>
    {
        using var ring = new Pen(Blue, 3.4f);
        g.DrawEllipse(ring, 11, 4, 16, 16);
        using var handle = Line(Blue, 5);
        g.DrawLine(handle, 12, 19, 5, 26);
    });

    public static Bitmap QueueArrow(int width, int height, bool up)
    {
        using var arrow = up ? Up(width) : Draw(width, g =>
            Fill(g, Blue, new(16, 29), new(28, 16), new(20.5f, 16), new(20.5f, 3), new(11.5f, 3), new(11.5f, 16), new(4, 16)));
        var padded = new Bitmap(width, height);
        using var canvas = Graphics.FromImage(padded);
        canvas.DrawImage(arrow, 0, (height - width) / 2, width, width);
        return padded;
    }

    /// <summary>The program's own icon (from the artwork), for every window's title bar.</summary>
    public static Icon Window()
    {
        using var stream = typeof(Pictures).Assembly.GetManifestResourceStream("ProTransfer.ico");
        if (stream != null) return new Icon(stream);
        using var bitmap = Transfer(32);
        return Icon.FromHandle(bitmap.GetHicon());
    }
}
