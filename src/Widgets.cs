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

/// <summary>A list that does not flicker and looks like the ones in Windows.</summary>
sealed class SmoothList : ListView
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
    }

    int lineCount;

    public void Write(string text, LogKind kind)
    {
        if (++lineCount > MostLines)
        {
            lineCount -= MostLines / 5;
            Select(0, GetFirstCharIndexFromLine(MostLines / 5));
            ReadOnly = false;
            SelectedText = "";
            ReadOnly = true;
        }
        Select(TextLength, 0);
        SelectionColor = kind switch
        {
            LogKind.Reply => Color.FromArgb(0, 128, 0),
            LogKind.Finished => Color.FromArgb(128, 0, 0),
            LogKind.Problem => Color.FromArgb(220, 0, 0),
            _ => Color.Black,
        };
        AppendText($"{(TextLength > 0 ? "\n" : "")}[{DateTime.Now:HH:mm:ss}] {text}");
        Native.ScrollToBottom(this);
    }
}

/// <summary>The strip along the very bottom.</summary>
sealed class BottomBar : TableLayoutPanel
{
    readonly Label status = Cell(ContentAlignment.MiddleLeft);

    public BottomBar(Func<int, int> scale)
    {
        Dock = DockStyle.Bottom;
        Height = scale(24);
        BackColor = Color.FromArgb(240, 240, 240);
        RowCount = 1;
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Add(status, 0);
        Add(new TransferBar { Dock = DockStyle.Fill, Margin = new Padding(scale(3)) }, scale(158));
        Add(Cell(ContentAlignment.MiddleRight, "0%"), scale(46));
        Add(Cell(ContentAlignment.MiddleLeft, "Elapsed: 00:00"), scale(112));
        Add(Cell(ContentAlignment.MiddleLeft, "Remaining: 00:00"), scale(126));
        Add(Cell(ContentAlignment.MiddleLeft, "Queue: 00:00:00"), scale(122));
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
        public TransferBar() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.White);
            e.Graphics.DrawRectangle(SystemPens.ControlDark, 0, 0, Width - 1, Height - 1);
        }
    }
}
