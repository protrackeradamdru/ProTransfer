namespace ProTransfer;

/// <summary>Flat white bars with a light blue highlight.</summary>
sealed class FlatRenderer : ToolStripProfessionalRenderer
{
    sealed class Colours : ProfessionalColorTable
    {
        static readonly Color Light = Color.FromArgb(229, 243, 255), Mid = Color.FromArgb(204, 232, 255), Edge = Color.FromArgb(153, 209, 255);
        public override Color ToolStripGradientBegin => Color.White;
        public override Color ToolStripGradientMiddle => Color.White;
        public override Color ToolStripGradientEnd => Color.White;
        public override Color MenuStripGradientBegin => Color.White;
        public override Color MenuStripGradientEnd => Color.White;
        public override Color ButtonSelectedGradientBegin => Light;
        public override Color ButtonSelectedGradientMiddle => Light;
        public override Color ButtonSelectedGradientEnd => Light;
        public override Color ButtonPressedGradientBegin => Mid;
        public override Color ButtonPressedGradientMiddle => Mid;
        public override Color ButtonPressedGradientEnd => Mid;
        public override Color ButtonCheckedGradientBegin => Mid;
        public override Color ButtonCheckedGradientMiddle => Mid;
        public override Color ButtonCheckedGradientEnd => Mid;
        public override Color ButtonSelectedBorder => Edge;
        public override Color MenuItemBorder => Edge;
        public override Color MenuItemSelected => Light;
        public override Color MenuItemSelectedGradientBegin => Light;
        public override Color MenuItemSelectedGradientEnd => Light;
        public override Color MenuItemPressedGradientBegin => Mid;
        public override Color MenuItemPressedGradientEnd => Mid;
    }

    public FlatRenderer() : base(new Colours()) => RoundedEdges = false;
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip is ToolStripDropDown) base.OnRenderToolStripBorder(e);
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
                ForeColor = item?.State == ItemState.Failed ? Color.FromArgb(220, 0, 0) : Color.Black,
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
}

/// <summary>The two-line bar under a panel. Green when that side is active.</summary>
sealed class TotalsBar : Control
{
    static readonly Color ActiveColour = Color.FromArgb(200, 238, 80);
    string totals = "", site = "";
    bool active;

    public TotalsBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
    }

    public bool Active { get => active; set { active = value; Invalidate(); } }
    public void Set(string newTotals, string newSite) { totals = newTotals; site = newSite; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(active ? ActiveColour : Color.FromArgb(240, 240, 240));
        e.Graphics.DrawLine(SystemPens.ControlDark, 0, 0, Width, 0);
        var half = Height / 2;
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(e.Graphics, totals, Font, new Rectangle(0, 1, Width, half), Color.Black, flags);
        TextRenderer.DrawText(e.Graphics, site, Font, new Rectangle(0, half, Width, half), Color.Black, flags);
    }
}

/// <summary>The log, bottom right.</summary>
sealed class LogBox : RichTextBox
{
    const int MostLines = 5000;

    public LogBox()
    {
        ReadOnly = true;
        BackColor = Color.White;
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
            SelectionColor = lines[from].Kind switch
            {
                LogKind.Reply => Color.FromArgb(0, 128, 0),
                LogKind.Finished => Color.FromArgb(128, 0, 0),
                LogKind.Problem => Color.FromArgb(220, 0, 0),
                _ => Color.Black,
            };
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
        BackColor = Color.FromArgb(240, 240, 240);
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

        public TransferBar() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.White);
            using (var fill = new SolidBrush(Color.FromArgb(150, 190, 60)))
                e.Graphics.FillRectangle(fill, 1, 1, (int)((Width - 2) * share), Height - 2);
            TextRenderer.DrawText(e.Graphics, text, Font, ClientRectangle, Color.Black, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            e.Graphics.DrawRectangle(SystemPens.ControlDark, 0, 0, Width - 1, Height - 1);
        }
    }
}
