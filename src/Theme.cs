using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ProTransfer;


/// <summary>
/// ProTransfer's colours, light and dark, and the code that puts them on every window.
/// The menu bar is dark in both, under a thin stripe of copper bars, as in Amiga demos.
/// </summary>
static class Theme
{
    public static bool Dark { get; private set; }

    // The icon's own green and blue, used for anything that means "this side" or "progress".
    public static readonly Color Green = Color.FromArgb(34, 179, 90);
    public static readonly Color Blue = Color.FromArgb(42, 143, 224);

    public static Color Window => Dark ? Color.FromArgb(27, 30, 36) : Color.White;
    public static Color Surface => Dark ? Color.FromArgb(35, 39, 47) : Color.FromArgb(243, 245, 248);
    public static Color Field => Dark ? Color.FromArgb(38, 42, 50) : Color.White;
    public static Color Border => Dark ? Color.FromArgb(52, 58, 69) : Color.FromArgb(217, 221, 227);
    public static Color Text => Dark ? Color.FromArgb(227, 231, 238) : Color.FromArgb(27, 31, 36);
    public static Color Muted => Dark ? Color.FromArgb(154, 163, 178) : Color.FromArgb(95, 103, 115);
    public static Color Heading => Dark ? Color.FromArgb(110, 178, 240) : Color.FromArgb(24, 95, 165);
    public static Color Button => Dark ? Color.FromArgb(43, 48, 57) : Color.FromArgb(240, 242, 245);
    public static Color ButtonEdge => Dark ? Color.FromArgb(69, 76, 88) : Color.FromArgb(200, 205, 212);
    public static Color Hover => Dark ? Color.FromArgb(48, 56, 70) : Color.FromArgb(226, 238, 252);
    public static Color Pressed => Dark ? Color.FromArgb(56, 68, 88) : Color.FromArgb(204, 224, 250);
    public static Color Failed => Dark ? Color.FromArgb(255, 107, 107) : Color.FromArgb(214, 48, 58);

    public static readonly Color MenuBar = Color.FromArgb(20, 22, 28);
    public static readonly Color MenuText = Color.FromArgb(217, 221, 229);
    public static readonly Color MenuHover = Color.FromArgb(42, 48, 64);

    /// <summary>The log's colours: plain, server replies, finished transfers, problems.</summary>
    public static Color LogText => Text;
    public static Color LogReply => Dark ? Color.FromArgb(76, 199, 122) : Color.FromArgb(29, 138, 70);
    public static Color LogFinished => Dark ? Color.FromArgb(224, 122, 154) : Color.FromArgb(168, 50, 74);
    public static Color LogProblem => Failed;

    /// <summary>The copper bars, top to bottom of the banner, run left to right.</summary>
    public static readonly Color[] Copper =
    [
        Color.FromArgb(194, 56, 156), Color.FromArgb(232, 52, 74), Color.FromArgb(240, 122, 42), Color.FromArgb(245, 192, 46),
        Color.FromArgb(139, 212, 58), Color.FromArgb(46, 211, 168), Color.FromArgb(42, 176, 239), Color.FromArgb(107, 92, 240),
    ];

    /// <summary>Raised after the colours change, so anything drawn by hand can draw again.</summary>
    public static event Action? Changed;

    /// <summary>Picks light or dark. "Same as Windows" follows the Windows setting for apps.</summary>
    public static void Use(Look look)
    {
        var dark = look switch { Look.Dark => true, Look.Light => false, _ => WindowsIsDark() };
        if (dark == Dark && dressedOnce) return;
        Dark = dark;
        dressedOnce = true;
        AppMode();
        foreach (Form form in Application.OpenForms) Apply(form);
        Changed?.Invoke();
    }

    static bool dressedOnce;

    static bool WindowsIsDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int light && light == 0; }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Call from a window's constructor: it is coloured as it opens, and again if the look changes.</summary>
    public static void Dress(Form form)
    {
        form.Load += (_, _) => Apply(form);
        form.HandleCreated += (_, _) => TitleBar(form);
    }

    /// <summary>Colours a window and everything in it.</summary>
    public static void Apply(Control control)
    {
        switch (control)
        {
            case Form form:
                form.BackColor = Window;
                form.ForeColor = Text;
                if (form.IsHandleCreated) TitleBar(form);
                break;
            case MenuStrip or ToolStrip:
                var strip = (ToolStrip)control;
                if (strip.Renderer is not FlatRenderer) strip.Renderer = new FlatRenderer();
                strip.BackColor = strip is MenuStrip ? MenuBar : Window;
                strip.ForeColor = strip is MenuStrip ? MenuText : Text;
                strip.Invalidate();
                break;
            case ListView list:
                list.BackColor = Window;
                list.ForeColor = Text;
                DrawHeaders(list);
                if (list.IsHandleCreated) DarkList(list);
                else list.HandleCreated += (_, _) => DarkList(list);
                list.Invalidate();
                break;
            case TreeView tree:
                tree.BackColor = Window;
                tree.ForeColor = Text;
                tree.LineColor = Muted;
                if (tree.IsHandleCreated) DarkScrollBars(tree);
                else tree.HandleCreated += (_, _) => DarkScrollBars(tree);
                break;
            case RichTextBox or TextBox or ComboBox or NumericUpDown or ListBox:
                if (control is ComboBox combo) combo.FlatStyle = FlatStyle.Standard; // Windows' own dark box (below) needs the standard style
                if (control is LogBox) control.BackColor = Window; // its text keeps a colour per line; Recolour swaps those
                else
                {
                    control.BackColor = Field;
                    control.ForeColor = Text;
                }
                if (control.IsHandleCreated) DarkBox(control);
                else control.HandleCreated += (_, _) => DarkBox(control);
                break;
            case System.Windows.Forms.Button button:
                if (Dark)
                {
                    button.FlatStyle = FlatStyle.Flat;
                    button.BackColor = Button;
                    button.ForeColor = Text;
                    button.FlatAppearance.BorderColor = ButtonEdge;
                    button.FlatAppearance.MouseOverBackColor = Hover;
                    button.FlatAppearance.MouseDownBackColor = Pressed;
                }
                else
                {
                    button.FlatStyle = FlatStyle.Standard;
                    button.UseVisualStyleBackColor = true;
                    button.ForeColor = SystemColors.ControlText;
                }
                break;
            case TabControl tabs:
                DrawTabs(tabs);
                break;
            case Label or CheckBox or RadioButton:
                control.ForeColor = control.Tag as string == "heading" ? Heading : Text;
                if (control.Tag as string == "band") control.BackColor = Surface;
                else if (control.Tag as string != "keep") control.BackColor = Color.Transparent;
                break;
            case SplitContainer split:
                split.BackColor = Border;
                split.Panel1.BackColor = split.Panel2.BackColor = Window;
                break;
            case TabPage page:
                page.UseVisualStyleBackColor = false;
                page.BackColor = Window;
                page.ForeColor = Text;
                break;
            case Panel or TableLayoutPanel or FlowLayoutPanel or UserControl:
                if (control.Tag as string != "keep") control.BackColor = control.Tag as string == "band" ? Surface : Window;
                control.ForeColor = Text;
                break;
        }
        if (control.ContextMenuStrip != null) Apply(control.ContextMenuStrip);
        foreach (Control inner in control.Controls) Apply(inner);
        control.Invalidate();
    }

    // ---- Windows' own parts ----

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    // Windows' unnamed switches that let scroll bars and other built-in parts follow dark mode (used by Explorer and Notepad).
    [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#133")] static extern bool AllowDarkModeForWindow(IntPtr window, bool allow);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();

    static void AppMode()
    {
        try { SetPreferredAppMode(Dark ? 2 : 3); FlushMenuThemes(); } // 2 = always dark, 3 = always light
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    internal static void AllowDark(IntPtr window)
    {
        try { AllowDarkModeForWindow(window, Dark); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string? app, string? ids);

    /// <summary>A dark title bar in dark mode (Windows 10 2004 and later; older ones keep a light one).</summary>
    static void TitleBar(Form form)
    {
        var on = Dark ? 1 : 0;
        try { DwmSetWindowAttribute(form.Handle, 20, ref on, sizeof(int)); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>Dark scroll bars where Windows offers them.</summary>
    static void DarkScrollBars(Control control)
    {
        try { SetWindowTheme(control.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>Text boxes, drop-down boxes and the like: Windows' own dark style for them (as in its file dialogs), edges included.</summary>
    static void DarkBox(Control control)
    {
        try
        {
            if (control is ComboBox or TextBox or NumericUpDown) SetWindowTheme(control.Handle, Dark ? "DarkMode_CFD" : null, null);
            else SetWindowTheme(control.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
            if (control is NumericUpDown number) foreach (Control part in number.Controls) SetWindowTheme(part.Handle, Dark ? "DarkMode_CFD" : null, null);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>Lists: the style Windows 11's File Explorer uses in dark, which draws no lines down the empty part.</summary>
    static void DarkList(ListView list)
    {
        try
        {
            // The list itself uses the dark Explorer style, which also makes its scroll bars dark.
            AllowDark(list.Handle);
            SetWindowTheme(list.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
            // The heading row past the last column is Windows' own drawing; its dark style keeps that part dark.
            var header = Native.HeaderOf(list);
            if (header != IntPtr.Zero) SetWindowTheme(header, Dark ? "DarkMode_ItemsView" : "Explorer", null);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    // ---- hand-drawn parts ----

    /// <summary>Column headings drawn in the theme's colours; the rows keep Windows' own drawing.</summary>
    static void DrawHeaders(ListView list)
    {
        if (list.OwnerDraw) return;
        list.OwnerDraw = true;
        list.DrawItem += (_, e) => e.DrawDefault = list.View != View.Details;
        list.DrawSubItem += (_, e) => DrawCell(list, e);
        list.DrawColumnHeader += (_, e) =>
        {
            using (var back = new SolidBrush(Surface)) e.Graphics.FillRectangle(back, e.Bounds);
            using (var edge = new Pen(Border))
            {
                e.Graphics.DrawLine(edge, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                e.Graphics.DrawLine(edge, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
            }
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                (e.Header?.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left);
            var room = Rectangle.Inflate(e.Bounds, -6, 0);
            TextRenderer.DrawText(e.Graphics, e.Header?.Text, list.Font, room, Muted, flags);
            if (list.Tag is (int sortColumn, bool descending) && e.ColumnIndex == sortColumn) SortMark(e.Graphics, e.Bounds, descending);
        };
    }

    public static Color Chosen => Dark ? Color.FromArgb(38, 79, 120) : Color.FromArgb(204, 228, 251);
    public static Color ChosenAway => Dark ? Color.FromArgb(47, 53, 66) : Color.FromArgb(229, 233, 239);

    /// <summary>One cell of a row: the row's background goes in with the first cell, then the icon and the text.</summary>
    static void DrawCell(ListView list, DrawListViewSubItemEventArgs e)
    {
        if (e.Item == null || e.SubItem == null) return;
        var chosen = e.Item.Selected;
        var back = chosen ? (list.Focused ? Chosen : ChosenAway) : Window;
        using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
        var area = e.Bounds;
        if (e.ColumnIndex == 0)
        {
            var images = list.SmallImageList;
            if (images != null && e.Item.ImageIndex >= 0 && e.Item.ImageIndex < images.Images.Count)
            {
                var size = images.ImageSize;
                e.Graphics.DrawImage(images.Images[e.Item.ImageIndex], area.Left + 3, area.Top + (area.Height - size.Height) / 2, size.Width, size.Height);
                area = new Rectangle(area.Left + size.Width + 5, area.Top, area.Width - size.Width - 5, area.Height);
            }
            else area = Rectangle.Inflate(area, -3, 0);
        }
        else area = Rectangle.Inflate(area, -5, 0);
        var align = list.Columns.Count > e.ColumnIndex && list.Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left;
        var ink = e.Item.ForeColor == Failed ? Failed : chosen && Dark ? Color.White : Text;
        TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, area, ink, align | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    static void SortMark(Graphics g, Rectangle bounds, bool descending)
    {
        var x = bounds.Left + bounds.Width / 2f;
        var y = bounds.Top + 2.5f;
        using var brush = new SolidBrush(Muted);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPolygon(brush, descending
            ? [new PointF(x - 3.5f, y), new PointF(x + 3.5f, y), new PointF(x, y + 3.5f)]
            : [new PointF(x - 3.5f, y + 3.5f), new PointF(x + 3.5f, y + 3.5f), new PointF(x, y)]);
    }

    static void DrawTabs(TabControl tabs)
    {
        if (tabs.DrawMode == TabDrawMode.OwnerDrawFixed) { tabs.Invalidate(); return; }
        tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
        tabs.DrawItem += (_, e) =>
        {
            var chosen = e.Index == tabs.SelectedIndex;
            using (var back = new SolidBrush(chosen ? Window : Surface)) e.Graphics.FillRectangle(back, e.Bounds);
            if (chosen) using (var line = new SolidBrush(Blue)) e.Graphics.FillRectangle(line, e.Bounds.Left, e.Bounds.Top, e.Bounds.Width, 2);
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds, chosen ? Text : Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
    }

    /// <summary>The copper-bar stripe at the very top of the main window.</summary>
    public sealed class Stripe : Control
    {
        public Stripe()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            using var brush = new LinearGradientBrush(ClientRectangle, Copper[0], Copper[^1], LinearGradientMode.Horizontal)
            {
                InterpolationColors = new ColorBlend { Colors = Copper, Positions = [.. Enumerable.Range(0, Copper.Length).Select(i => i / (float)(Copper.Length - 1))] },
            };
            e.Graphics.FillRectangle(brush, ClientRectangle);
        }
    }
}
