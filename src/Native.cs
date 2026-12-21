using System.Runtime.InteropServices;

namespace ProTransfer;

/// <summary>The few direct Windows calls that the .NET controls do not cover.</summary>
static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShFileInfo
    {
        public IntPtr Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HeaderItem
    {
        public uint Mask;
        public int Width;
        public IntPtr Text;
        public IntPtr Bitmap;
        public int TextMax;
        public int Format;
        public IntPtr Param;
        public int Image;
        public int Order;
        public uint Type;
        public IntPtr Filter;
        public uint State;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref ShFileInfo info, int size, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern IntPtr SendHeaderMessage(IntPtr window, int message, IntPtr w, ref HeaderItem item);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern IntPtr SendScroll(IntPtr window, int message, IntPtr w, ref Point point);
    [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr window, IntPtr area, IntPtr region, uint flags);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr window, string app, string? ids);

    public static void UseExplorerLook(Control control)
    {
        SetWindowTheme(control.Handle, Theme.Dark ? (control is ListView ? "DarkMode_ItemsView" : "DarkMode_Explorer") : "Explorer", null);
        if (control is ListView list && HeaderOf(list) is var header && header != IntPtr.Zero) SetWindowTheme(header, Theme.Dark ? "DarkMode_ItemsView" : "Explorer", null);
    }

    /// <summary>While a name is being edited, marks only its first part, so the ending is not typed over by accident.</summary>
    public static void MarkName(ListView list, int length)
    {
        const int getEditor = 0x1018, setMarked = 0xB1;
        var editor = SendMessageW(list.Handle, getEditor, IntPtr.Zero, IntPtr.Zero);
        if (editor != IntPtr.Zero && length > 0) SendMessageW(editor, setMarked, IntPtr.Zero, length);
    }

    /// <summary>How far a text box has been scrolled, in pixels.</summary>
    public static Point GetScroll(RichTextBox box)
    {
        var at = new Point();
        SendScroll(box.Handle, 0x400 + 221, IntPtr.Zero, ref at);
        return at;
    }

    public static void SetScroll(RichTextBox box, Point at) => SendScroll(box.Handle, 0x400 + 222, IntPtr.Zero, ref at);

    /// <summary>Stops a control repainting while many changes are made to it.</summary>
    public static void HoldDrawing(Control control, bool hold)
    {
        const int setRedraw = 0x0B;
        SendMessageW(control.Handle, setRedraw, hold ? 0 : 1, IntPtr.Zero);
        const uint all = 0x1 | 0x4 | 0x400; // the inside, its background, and the scroll bars round it
        if (!hold) RedrawWindow(control.Handle, IntPtr.Zero, IntPtr.Zero, all);
    }

    public static void ScrollToBottom(Control control)
    {
        const int verticalScroll = 0x115, toBottom = 7;
        SendMessageW(control.Handle, verticalScroll, toBottom, IntPtr.Zero);
    }

    /// <summary>The icon Windows uses for a kind of file. Does not open the file.</summary>
    public static Bitmap? FileIcon(string nameOrExtension, bool folder)
    {
        const uint icon = 0x100, small = 0x1, byAttributes = 0x10;
        var info = new ShFileInfo();
        SHGetFileInfoW(nameOrExtension, folder ? 0x10u : 0x80u, ref info, Marshal.SizeOf<ShFileInfo>(), icon | small | byAttributes);
        if (info.Icon == IntPtr.Zero) return null;
        try
        {
            using var wrapped = Icon.FromHandle(info.Icon);
            return wrapped.ToBitmap();
        }
        finally { DestroyIcon(info.Icon); }
    }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect area);
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }

    /// <summary>The column-heading row of a list, or null when it has none.</summary>
    public static IntPtr HeaderOf(ListView list) => SendMessageW(list.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);

    public static int? HeaderHeight(ListView list)
    {
        var header = HeaderOf(list);
        return header != IntPtr.Zero && GetWindowRect(header, out var area) ? area.Bottom - area.Top : null;
    }

    /// <summary>Shows the small arrow on the column the list is sorted by.</summary>
    public static void ShowSortArrow(ListView list, int column, bool descending)
    {
        list.Tag = (column, descending); // for headings drawn by the theme
        list.Invalidate();
        const int getHeader = 0x101F, getItem = 0x120B, setItem = 0x120C;
        const int up = 0x400, down = 0x200;
        const uint format = 0x4;
        var header = SendMessageW(list.Handle, getHeader, IntPtr.Zero, IntPtr.Zero);
        for (var i = 0; i < list.Columns.Count; i++)
        {
            var item = new HeaderItem { Mask = format };
            SendHeaderMessage(header, getItem, i, ref item);
            item.Format &= ~(up | down);
            if (i == column) item.Format |= descending ? down : up;
            SendHeaderMessage(header, setItem, i, ref item);
        }
    }
}
