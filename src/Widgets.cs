namespace ProTransfer;

/// <summary>Flat white bars with a light blue highlight.</summary>
sealed class FlatRenderer : ToolStripProfessionalRenderer
{
    /// <summary>Colours read from the theme each time, so a change of look shows at once.</summary>
    sealed class Colours : ProfessionalColorTable
    {
        public Colours() => UseSystemColors = false;
        public override Color ToolStripGradientBegin => Theme.Window;
        public override Color ToolStripGradientMiddle => Theme.Window;
        public override Color ToolStripGradientEnd => Theme.Window;
        public override Color MenuStripGradientBegin => Theme.MenuBar;
        public override Color MenuStripGradientEnd => Theme.MenuBar;
        public override Color ToolStripDropDownBackground => Theme.Field;
        public override Color ImageMarginGradientBegin => Theme.Field;
        public override Color ImageMarginGradientMiddle => Theme.Field;
        public override Color ImageMarginGradientEnd => Theme.Field;
        public override Color MenuBorder => Theme.Border;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
        public override Color ButtonSelectedGradientBegin => Theme.Hover;
        public override Color ButtonSelectedGradientMiddle => Theme.Hover;
        public override Color ButtonSelectedGradientEnd => Theme.Hover;
        public override Color ButtonSelectedHighlight => Theme.Hover;
        public override Color ButtonPressedGradientBegin => Theme.Pressed;
        public override Color ButtonPressedGradientMiddle => Theme.Pressed;
        public override Color ButtonPressedGradientEnd => Theme.Pressed;
        public override Color ButtonCheckedGradientBegin => Theme.Pressed;
        public override Color ButtonCheckedGradientMiddle => Theme.Pressed;
        public override Color ButtonCheckedGradientEnd => Theme.Pressed;
        public override Color ButtonSelectedBorder => Theme.Hover;
        public override Color ButtonPressedBorder => Theme.Pressed;
        public override Color MenuItemBorder => Theme.Hover;
        public override Color MenuItemSelected => Theme.Hover;
        public override Color MenuItemSelectedGradientBegin => Theme.MenuHover;
        public override Color MenuItemSelectedGradientEnd => Theme.MenuHover;
        public override Color MenuItemPressedGradientBegin => Theme.MenuHover;
        public override Color MenuItemPressedGradientEnd => Theme.MenuHover;
        public override Color CheckBackground => Theme.Pressed;
        public override Color CheckSelectedBackground => Theme.Pressed;
        public override Color CheckPressedBackground => Theme.Pressed;
    }

    public FlatRenderer() : base(new Colours()) => RoundedEdges = false;

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip is ToolStripDropDown) using (var edge = new Pen(Theme.Border)) e.Graphics.DrawRectangle(edge, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
    }

    /// <summary>Items on the dark menu bar get light text; a highlighted item in a drop-down list uses the hover colour of its own list.</summary>
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Owner is MenuStrip || !e.Item.Selected || !e.Item.Enabled) { base.OnRenderMenuItemBackground(e); return; }
        using var back = new SolidBrush(Theme.Hover);
        e.Graphics.FillRectangle(back, 2, 0, e.Item.Width - 4, e.Item.Height);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = !e.Item.Enabled ? (e.Item.Owner is MenuStrip ? Color.FromArgb(110, 116, 128) : Theme.Muted)
            : e.Item.Owner is MenuStrip ? Theme.MenuText
            : e.Item.ForeColor == Color.Gray ? Theme.Muted : Theme.Text;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Owner is MenuStrip ? Theme.MenuText : Theme.Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var box = new Rectangle(e.ImageRectangle.Left - 1, e.ImageRectangle.Top - 1, e.ImageRectangle.Width + 2, e.ImageRectangle.Height + 2);
        using (var back = new SolidBrush(Theme.Pressed)) e.Graphics.FillRectangle(back, box);
        using var tick = new Pen(Theme.Text, 1.6f);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var (x, y, w, h) = (box.Left, box.Top, box.Width, box.Height);
        e.Graphics.DrawLines(tick, [new PointF(x + w * 0.25f, y + h * 0.52f), new PointF(x + w * 0.43f, y + h * 0.7f), new PointF(x + w * 0.76f, y + h * 0.32f)]);
    }
}

/// <summary>The queue, bottom left.</summary>
sealed class QueueList : SmoothList
{
    readonly TransferQueue queue;
    int shownVersion = -1;

    public QueueList(TransferQueue queue, Func<int, int> scale)
    {
        this.queue = queue;
        Columns.Add("Name");
        Columns.Add("Target");
        Columns.Add("Size", scale(80), HorizontalAlignment.Right);
        Columns.Add("Remark");
        SmallImageList = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(scale(16), scale(18)) };
        SmallImageList.Images.Add(Pictures.QueueArrow(scale(16), scale(18), up: true));
        SmallImageList.Images.Add(Pictures.QueueArrow(scale(16), scale(18), up: false));
        RetrieveVirtualItem += (_, e) =>
        {
            var item = queue.At(e.ItemIndex); // it may have finished a moment ago
            e.Item = new ListViewItem([item?.Source ?? "", item?.Target ?? "", item is { IsFolder: false } ? Display.Size(item.Size) : "", item?.Remark ?? ""], item is { Upload: false } ? 1 : 0)
            {
                ForeColor = item?.State == ItemState.Failed ? Theme.Failed : Theme.Text,
            };
        };
        ClientSizeChanged += (_, _) =>
        {
            var spare = Math.Max(scale(300), ClientSize.Width - Columns[2].Width - scale(2));
            Columns[1].Width = spare * 36 / 100;
            Columns[3].Width = spare * 24 / 100;
            Columns[0].Width = spare - Columns[1].Width - Columns[3].Width;
        };
    }

    public List<int> Chosen() => SelectedIndices.Cast<int>().ToList();

    public void Choose(IEnumerable<int> places)
    {
        SelectedIndices.Clear();
        foreach (var place in places) if (place >= 0 && place < VirtualListSize) SelectedIndices.Add(place);
    }

    public Action? BeforeShortcut { get; set; }

    /// <summary>The right-click menu's keys work while the list has the focus.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (ContextMenuStrip != null && Find(ContextMenuStrip.Items, keyData) is ToolStripMenuItem hit)
        {
            BeforeShortcut?.Invoke(); // greys out what does not apply right now
            if (hit.Enabled) hit.PerformClick();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);

        static ToolStripMenuItem? Find(ToolStripItemCollection items, Keys keys)
        {
            foreach (var item in items.OfType<ToolStripMenuItem>())
                if (item.ShortcutKeys == keys && keys != Keys.None) return item;
                else if (Find(item.DropDownItems, keys) is ToolStripMenuItem inner) return inner;
            return null;
        }
    }

    public void UpdateNow()
    {
        var version = queue.Version;
        if (version == shownVersion) return;
        shownVersion = version;
        var count = queue.Count;
        if (count < VirtualListSize) SelectedIndices.Clear(); // places have moved, so an old selection means nothing
        VirtualListSize = count;
        Invalidate();
    }
}

/// <summary>A list that does not flicker and looks like the ones in Windows.</summary>
class SmoothList : ListView
{
    public SmoothList()
    {
        DoubleBuffered = true;
        View = View.Details;
        FullRowSelect = true;
        HideSelection = false;
        VirtualMode = true; // only visible rows are made, so huge folders stay quick
        BorderStyle = BorderStyle.None;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.UseExplorerLook(this);
    }

    /// <summary>
    /// Windows draws faint lines down the empty part of a list in its dark style, so that part is painted
    /// over in the list's own colour once Windows has drawn.
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x000F || !Theme.Dark || View != View.Details) return; // WM_PAINT
        var top = 0;
        if (VirtualListSize > 0)
        {
            var last = Math.Min(VirtualListSize - 1, (TopItem?.Index ?? 0) + ClientSize.Height / Math.Max(1, GetItemRect(0).Height) + 1);
            top = GetItemRect(last).Bottom;
        }
        else if (Native.HeaderHeight(this) is int header) top = header;
        if (top >= ClientSize.Height) return;
        using var g = CreateGraphics();
        using var brush = new SolidBrush(BackColor);
        g.FillRectangle(brush, 0, Math.Max(top, 0), ClientSize.Width, ClientSize.Height - Math.Max(top, 0));
    }
}

/// <summary>The two-line bar under a panel. Green when that side is active.</summary>
sealed class TotalsBar : Control
{
    string totals = "", site = "";
    bool active;

    public TotalsBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Theme.Changed += Invalidate;
    }

    public bool Active { get => active; set { active = value; Invalidate(); } }
    public void Set(string newTotals, string newSite) { totals = newTotals; site = newSite; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(active ? Theme.Green : Theme.Surface);
        using (var edge = new Pen(active ? Theme.Green : Theme.Border)) e.Graphics.DrawLine(edge, 0, 0, Width, 0);
        var half = Height / 2;
        var ink = active ? Color.White : Theme.Text;
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, totals, Font, new Rectangle(0, 1, Width, half), ink, flags);
        TextRenderer.DrawText(e.Graphics, site, Font, new Rectangle(0, half, Width, half), active ? Color.FromArgb(225, 255, 235) : Theme.Muted, flags);
    }
}

/// <summary>The log, bottom right.</summary>
sealed class LogBox : RichTextBox
{
    const int MostLines = 5000;

    public LogBox()
    {
        ReadOnly = true;
        BackColor = Theme.Window;
        BorderStyle = BorderStyle.None;
        Dock = DockStyle.Fill;
        WordWrap = false;
        DetectUrls = false;
        HideSelection = false;
        Margin = Padding.Empty;

        var copy = new ToolStripMenuItem("Copy", null, (_, _) => ToClipboard(SelectedText)) { ShortcutKeyDisplayString = "Ctrl+C" };
        var copyAll = new ToolStripMenuItem("Copy All", null, (_, _) => ToClipboard(Text));
        var menu = new ContextMenuStrip { Renderer = new FlatRenderer() };
        menu.Items.AddRange([copy, copyAll]);
        menu.Opening += (_, _) => (copy.Enabled, copyAll.Enabled) = (SelectionLength > 0, TextLength > 0);
        ContextMenuStrip = menu;
    }

    /// <summary>As plain text, with line ends that Notepad and the like understand.</summary>
    static void ToClipboard(string text)
    {
        try { if (text.Length > 0) Clipboard.SetText(text.ReplaceLineEndings("\r\n")); }
        catch (System.Runtime.InteropServices.ExternalException) { } // another program is holding the clipboard
    }

    /// <summary>More than this at once could not be read anyway, so the middle is left out. Problems are always shown.</summary>
    const int MostAtOnce = 400;

    readonly List<(string Text, LogKind Kind)> pending = [];
    readonly System.Windows.Forms.Timer beat = new() { Interval = 100 };
    int lineCount;

    /// <summary>Can be called from anywhere. Lines are gathered and drawn together, so a busy log cannot hold up the window.</summary>
    /// <summary>Also given each line, when the log is being saved to a file.</summary>
    public LogFile? File { get; set; }

    public void Write(string text, LogKind kind)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {text}";
        lock (pending) pending.Add((line, kind));
        File?.Write(line);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        beat.Tick += (_, _) => Draw();
        beat.Start();
    }

    static Color Colour(LogKind kind) => kind switch
    {
        LogKind.Reply => Theme.LogReply,
        LogKind.Finished => Theme.LogFinished,
        LogKind.Problem => Theme.LogProblem,
        _ => Theme.LogText,
    };

    /// <summary>
    /// After a change of look, swaps the old colours for the new ones in the text already shown.
    /// Each kind of line has its own colour in each look, so the swap can be done in the colour table alone.
    /// </summary>
    public void Recolour(Dictionary<LogKind, Color> before)
    {
        BackColor = Theme.Window;
        if (TextLength == 0) return;
        var rtf = Rtf ?? "";
        var start = rtf.IndexOf(@"{\colortbl", StringComparison.Ordinal);
        if (start < 0) return;
        var end = rtf.IndexOf('}', start);
        var table = rtf[start..end];
        foreach (var kind in Enum.GetValues<LogKind>())
        {
            var (old, now) = (before[kind], Colour(kind));
            table = table.Replace($"\\red{old.R}\\green{old.G}\\blue{old.B};", $"\\red{now.R}\\green{now.G}\\blue{now.B};");
        }
        var (markStart, markLength) = (SelectionStart, SelectionLength);
        var scroll = Native.GetScroll(this);
        Native.HoldDrawing(this, true);
        Rtf = rtf[..start] + table + rtf[end..];
        Select(markStart, markLength);
        Native.SetScroll(this, scroll);
        Native.HoldDrawing(this, false);
    }

    public static Dictionary<LogKind, Color> CurrentColours() => Enum.GetValues<LogKind>().ToDictionary(k => k, Colour);

    /// <summary>Starts with everything another log box holds.</summary>
    public void CopyFrom(LogBox other)
    {
        Rtf = other.Rtf;
        lineCount = other.lineCount;
        Select(TextLength, 0);
        Native.ScrollToBottom(this);
        Native.SetScroll(this, new Point(0, Native.GetScroll(this).Y));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            beat.Dispose();
            ContextMenuStrip?.Dispose();
        }
        base.Dispose(disposing);
    }

    void Draw()
    {
        List<(string Text, LogKind Kind)> lines;
        lock (pending)
        {
            if (pending.Count == 0) return;
            lines = [.. pending];
            pending.Clear();
        }
        if (lines.Count > MostAtOnce) lines = lines.Where((line, i) => i >= lines.Count - MostAtOnce || line.Kind == LogKind.Problem).ToList();

        Append(lines);
        Drawn?.Invoke(lines);
    }

    /// <summary>Lines that were just drawn, for a second view of the same log.</summary>
    public event Action<List<(string Text, LogKind Kind)>>? Drawn;

    /// <summary>True when the newest line is in view.</summary>
    bool AtEnd => TextLength == 0 || GetPositionFromCharIndex(TextLength).Y <= ClientSize.Height + Font.Height;

    public void Append(List<(string Text, LogKind Kind)> lines)
    {
        // Anyone reading further up, or with text marked to copy, is left where they are.
        var (markStart, markLength) = (SelectionStart, SelectionLength);
        var before = Native.GetScroll(this);
        var follow = AtEnd && markLength == 0;
        Native.HoldDrawing(this, true);
        if ((lineCount += lines.Count) > MostLines)
        {
            Select(0, GetFirstCharIndexFromLine(MostLines / 5));
            ReadOnly = false;
            SelectedText = "";
            ReadOnly = true;
            lineCount -= MostLines / 5;
        }
        // Neighbouring lines of one colour go in together.
        for (var from = 0; from < lines.Count;)
        {
            var to = from;
            while (to < lines.Count && lines[to].Kind == lines[from].Kind) to++;
            Select(TextLength, 0);
            SelectionColor = Colour(lines[from].Kind);
            AppendText((TextLength > 0 ? "\n" : "") + string.Join('\n', lines.Skip(from).Take(to - from).Select(l => l.Text)));
            from = to;
        }
        if (follow)
        {
            Native.ScrollToBottom(this);
            Native.SetScroll(this, new Point(before.X, Native.GetScroll(this).Y)); // long lines must not drag the view sideways
        }
        else
        {
            Select(markStart, markLength);
            Native.SetScroll(this, before);
        }
        Native.HoldDrawing(this, false);
    }
}

/// <summary>The strip along the very bottom.</summary>
sealed class BottomBar : TableLayoutPanel
{
    readonly TransferBar bar;
    readonly Label percent = Cell(ContentAlignment.MiddleRight), elapsed = Cell(ContentAlignment.MiddleLeft),
        remaining = Cell(ContentAlignment.MiddleLeft), queueTime = Cell(ContentAlignment.MiddleLeft);

    /// <summary>Nothing running shows as all zeros.</summary>
    public void Show(Progress now)
    {
        var share = now.Size > 0 ? (double)now.Done / now.Size : 0;
        status.Text = now.Doing ?? "";
        bar.Set(share, now.Running ? $"{Display.Size(now.Done)} ({Display.Size((long)now.Speed)}/s)" : "");
        percent.Text = $"{(int)(share * 100)}%";
        elapsed.Text = $"Elapsed: {Display.Time(now.Elapsed)}";
        remaining.Text = now.Running && now.Remaining == null ? "Remaining: ??:??" : $"Remaining: {Display.Time(now.Remaining ?? TimeSpan.Zero)}";
        queueTime.Text = now.Running && now.Queue == null ? "Queue: ??:??:??" : $"Queue: {Display.Time(now.Queue ?? TimeSpan.Zero, hours: true)}";
    }

    readonly Label status = Cell(ContentAlignment.MiddleLeft);

    public BottomBar(Func<int, int> scale)
    {
        Dock = DockStyle.Bottom;
        Height = scale(24);
        Tag = "band";
        RowCount = 1;
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Add(status, 0);
        Add(bar = new TransferBar { Dock = DockStyle.Fill, Margin = new Padding(scale(3)) }, scale(158));
        Add(percent, scale(46));
        Add(elapsed, scale(112));
        Add(remaining, scale(126));
        Add(queueTime, scale(122));
        Show(default);
    }

    static Label Cell(ContentAlignment align, string text = "") =>
        new() { Text = text, TextAlign = align, Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false };

    void Add(Control control, int width)
    {
        ColumnStyles.Add(width == 0 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.Absolute, width));
        Controls.Add(control, ColumnCount++, 0);
    }

    sealed class TransferBar : Control
    {
        double share;
        string text = "";

        public void Set(double newShare, string newText)
        {
            if (share == newShare && text == newText) return;
            (share, text) = (Math.Clamp(newShare, 0, 1), newText);
            Invalidate();
        }

        public TransferBar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Theme.Changed += Invalidate;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Field);
            var done = (int)((Width - 2) * share);
            if (done > 0)
                using (var fill = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(1, 1, Math.Max(2, Width - 2), Height - 2), Theme.Green, Theme.Blue, System.Drawing.Drawing2D.LinearGradientMode.Horizontal))
                    e.Graphics.FillRectangle(fill, 1, 1, done, Height - 2);
            TextRenderer.DrawText(e.Graphics, text, Font, Rectangle.Inflate(ClientRectangle, -4, 0), done > Width / 3 ? Color.White : Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            using var edge = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        }
    }
}
