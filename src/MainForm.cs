namespace ProTransfer;

sealed class MainForm : Form
{
    readonly FilePanel left, right;
    readonly SplitContainer rows, top, bottom;
    readonly SiteStore sites = new();
    FilePanel active;

    public MainForm()
    {
        Text = "ProTransfer";
        Icon = Pictures.Window();
        Font = new Font("Segoe UI", 9);
        BackColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(S(1370), S(740));
        MinimumSize = new Size(S(800), S(500));
        KeyPreview = true;

        var log = new LogBox();
        left = new FilePanel(S, log, "L");
        right = new FilePanel(S, log, "R");
        active = left;
        left.Activated += (_, _) => Activate(left);
        right.Activated += (_, _) => Activate(right);
        foreach (var panel in new[] { left, right })
        {
            panel.ConnectMenuOpening += items => FillConnectMenu(items, panel);
            panel.Connected += site => HasConnected(panel, site, log);
        }

        var queue = new SmoothList();
        queue.Columns.Add("Name", S(660));
        queue.RetrieveVirtualItem += (_, e) => e.Item = new ListViewItem("");
        queue.ClientSizeChanged += (_, _) => queue.Columns[0].Width = Math.Max(S(120), queue.ClientSize.Width - S(2));

        top = Split(Orientation.Vertical, left, right);
        bottom = Split(Orientation.Vertical, queue, log);
        rows = Split(Orientation.Horizontal, top, bottom);
        // The divider runs straight down the window, as one line.
        top.SplitterMoved += (_, _) => Match(top, bottom);
        bottom.SplitterMoved += (_, _) => Match(bottom, top);

        var menu = MakeMenu();
        Controls.Add(rows);
        Controls.Add(new BottomBar(S));
        Controls.Add(menu);
        MainMenuStrip = menu;
        Activate(left);

        if (sites.Load() is string problem) log.Write(problem, LogKind.Problem);
    }

    void OpenSiteManager()
    {
        using var window = new SiteManager(sites, S);
        window.ShowDialog(this);
        if (window.ToConnect is Site site) ServerPanel.Connect(site);
    }

    /// <summary>The side a new connection goes to: the active one if it shows servers, otherwise the right.</summary>
    FilePanel ServerPanel => active.IsServerSide ? active : right;

    void OpenQuickConnect(FilePanel panel)
    {
        using var window = new QuickConnect(S);
        if (window.ShowDialog(this) == DialogResult.OK) panel.Connect(window.Chosen!);
    }

    void FillConnectMenu(ToolStripItemCollection items, FilePanel panel)
    {
        items.Add(new ToolStripMenuItem("Quick Connect", null, (_, _) => OpenQuickConnect(panel)) { ShortcutKeyDisplayString = "F8" });
        items.Add(new ToolStripSeparator());
        var history = new ToolStripMenuItem("History") { Enabled = sites.History.Count > 0 };
        foreach (var used in sites.History)
            history.DropDownItems.Add(Entry(sites.Find(used.Id) ?? used));
        items.Add(history);
        if (sites.Root.CountSites() + sites.Root.Groups.Count > 0) items.Add(new ToolStripSeparator());
        AddGroup(items, sites.Root);

        void AddGroup(ToolStripItemCollection into, SiteGroup group)
        {
            foreach (var child in group.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var inner = new ToolStripMenuItem(Plain(child.Name)) { Enabled = child.CountSites() > 0 };
                AddGroup(inner.DropDownItems, child);
                into.Add(inner);
            }
            foreach (var site in group.Sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)) into.Add(Entry(site));
        }

        ToolStripMenuItem Entry(Site site) => new(Plain(site.Name), null, (_, _) => panel.Connect(site)) { Enabled = site.Address.Length > 0 };
        static string Plain(string text) => text.Replace("&", "&&"); // otherwise menus underline the next letter
    }

    void HasConnected(FilePanel panel, Site site, LogBox log)
    {
        try { sites.Connected(site); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Write($"The history could not be saved: {e.Message}", LogKind.Problem); }
        var other = panel == left ? right : left;
        if (site.LocalPath.Length > 0 && !other.IsServerSide) other.Open(site.LocalPath);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        left.Shut();
        right.Shut();
        base.OnFormClosed(e);
    }

    int S(int size) => (int)Math.Round(size * DeviceDpi / 96.0);

    SplitContainer Split(Orientation direction, Control first, Control second)
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = direction,
            SplitterWidth = S(4),
            BackColor = Color.FromArgb(225, 225, 225),
            TabStop = false,
            Margin = Padding.Empty,
        };
        split.Panel1.BackColor = split.Panel2.BackColor = Color.White;
        split.Panel1.Controls.Add(first);
        split.Panel2.Controls.Add(second);
        return split;
    }

    static void Match(SplitContainer from, SplitContainer to)
    {
        if (to.SplitterDistance != from.SplitterDistance && from.Width == to.Width) to.SplitterDistance = from.SplitterDistance;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        foreach (var split in new[] { top, bottom })
        {
            split.Panel1MinSize = split.Panel2MinSize = S(250);
            split.SplitterDistance = (split.Width - split.SplitterWidth) / 2;
        }
        rows.Panel1MinSize = S(220);
        rows.Panel2MinSize = S(70);
        rows.SplitterDistance = rows.Height * 3 / 4;

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        var start = Directory.Exists(desktop) ? desktop : Folders.ThisPc;
        left.Open(start);
        right.ShowSide(server: true); // normally the PC is on the left and a server on the right
        right.SetLocalFolder(start);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        left.FocusList();
    }

    void Activate(FilePanel panel)
    {
        active = panel;
        left.IsActive = panel == left;
        right.IsActive = panel == right;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Tab && (left.ListHasFocus || right.ListHasFocus))
        {
            (left.ListHasFocus ? right : left).FocusList();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    MenuStrip MakeMenu()
    {
        var menu = new MenuStrip { Renderer = new FlatRenderer(), Padding = new Padding(0, S(2), 0, S(2)) };
        Add("Session", Item("Quick Connect", () => OpenQuickConnect(ServerPanel), Keys.F8), Item("Disconnect", () => ServerPanel.Disconnect()), new ToolStripSeparator(), Item("Exit", Close));
        Add("Sites", Item("Site Manager", OpenSiteManager));
        Add("Options");
        Add("Queue", Item("Start"), Item("Pause"));
        Add("Commands");
        Add("Tools");
        Add("Directory", Item("Parent Directory", () => active.GoUp()), Item("Refresh", () => active.Reload(), Keys.F5));
        Add("View");
        Add("Help");
        return menu;

        void Add(string name, params ToolStripItem[] items) => menu.Items.Add(new ToolStripMenuItem(name, null, items));

        // An item with nothing behind it yet is greyed out.
        static ToolStripMenuItem Item(string name, Action? click = null, Keys keys = Keys.None)
        {
            var item = new ToolStripMenuItem(name) { Enabled = click != null, ShortcutKeys = keys };
            if (click != null) item.Click += (_, _) => click();
            return item;
        }
    }
}
