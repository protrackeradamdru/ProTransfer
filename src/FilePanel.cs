namespace ProTransfer;

/// <summary>One side of the window: buttons, path box, file list and totals.</summary>
sealed class FilePanel : TableLayoutPanel
{
    readonly Func<int, int> scale;
    readonly LogBox log;
    readonly ToolStrip buttons, pathButtons;
    readonly ComboBox pathBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    readonly SmoothList list = new();
    readonly TotalsBar totals = new();
    readonly ImageList icons;
    ToolStripButton? up;

    Listing? listing;
    string current = Folders.ThisPc;
    bool serverSide;
    SortBy sortBy = SortBy.Name;
    bool descending;
    int readNumber;

    public event EventHandler? Activated;

    public FilePanel(Func<int, int> scale, LogBox log)
    {
        this.scale = scale;
        this.log = log;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = Color.White;

        icons = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(scale(16), scale(18)) };
        AddIcon("parent", Pictures.ParentFolder(scale(16)));
        buttons = Bar(scale(26));
        pathButtons = Bar(scale(16));

        list.SmallImageList = icons;
        list.RetrieveVirtualItem += (_, e) => e.Item = MakeRow(e.ItemIndex);
        list.SearchForVirtualItem += (_, e) => e.Index = FindByTyping(e.Text ?? "", e.StartIndex);
        list.ColumnClick += (_, e) => SortByColumn(e.Column);
        list.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenFocused(); };
        list.KeyDown += ListKeyDown;
        list.ClientSizeChanged += (_, _) => FitNameColumn();

        var pathRow = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pathBox.Margin = new Padding(scale(2), scale(6), scale(3), 0);
        pathBox.DropDown += (_, _) => FillPathMenu();
        pathBox.SelectionChangeCommitted += (_, _) =>
        {
            var chosen = pathBox.SelectedItem?.ToString();
            if (chosen != null) BeginInvoke(() => Open(chosen));
        };
        pathBox.KeyDown += PathKeyDown;
        pathRow.Controls.Add(pathButtons, 0, 0);
        pathRow.Controls.Add(pathBox, 1, 0);

        ColumnCount = 1;
        RowCount = 4;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, scale(38)));
        RowStyles.Add(new RowStyle(SizeType.Absolute, scale(37)));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, scale(40)));
        Controls.Add(buttons, 0, 0);
        Controls.Add(pathRow, 0, 1);
        Controls.Add(list, 0, 2);
        Controls.Add(totals, 0, 3);

        Enter += (_, _) => Activated?.Invoke(this, EventArgs.Empty);
        foreach (var control in new Control[] { buttons, pathButtons, totals })
            control.MouseDown += (_, _) => FocusList();

        ShowSide(server: false);
    }

    public bool IsActive { set => totals.Active = value; }
    public bool ListHasFocus => list.Focused;
    public void FocusList() => list.Focus();

    ToolStrip Bar(int imageSize) => new()
    {
        Dock = DockStyle.Fill,
        GripStyle = ToolStripGripStyle.Hidden,
        ImageScalingSize = new Size(imageSize, imageSize),
        Renderer = new FlatRenderer(),
        Margin = Padding.Empty,
        Padding = new Padding(scale(4), 0, 0, 0),
        CanOverflow = false,
        AutoSize = true,
    };

    static ToolStripButton Button(string tip, Bitmap picture, Action? click)
    {
        var button = new ToolStripButton(picture) { ToolTipText = tip, Enabled = click != null };
        if (click != null) button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Swaps this side between the PC and a server. Servers arrive in a later piece.</summary>
    void ShowSide(bool server)
    {
        serverSide = server;
        var big = scale(26);
        var small = scale(16);

        buttons.SuspendLayout();
        buttons.Items.Clear();
        if (server)
        {
            buttons.Items.Add(Button("Connect", Pictures.Connect(big), null));
            buttons.Items.Add(Button("Disconnect", Pictures.Disconnect(big), null));
            buttons.Items.Add(Button("Stop", Pictures.Stop(big), null));
        }
        else
        {
            buttons.Items.Add(new ToolStripLabel("Local Browser") { ForeColor = Color.Gray, Font = new Font("Segoe UI", 11), Padding = new Padding(0, 0, scale(8), 0) });
        }
        buttons.Items.Add(Button("Pause", Pictures.Pause(big), null));
        buttons.Items.Add(new ToolStripSplitButton(Pictures.Play(big)) { ToolTipText = "Start queue", Enabled = false });
        buttons.Items.Add(Button("Transfer selected", Pictures.Transfer(big), null));
        buttons.Items.Add(Button("Refresh", Pictures.Refresh(big), server ? null : Reload));
        var side = Button(server ? "Show my PC" : "Show a server", server ? Pictures.Globe(big) : Pictures.House(big), () => ShowSide(!serverSide));
        side.Checked = !server;
        buttons.Items.Add(side);
        foreach (ToolStripItem item in buttons.Items) item.Margin = new Padding(scale(1), scale(2), scale(3), scale(2));
        buttons.ResumeLayout();

        pathButtons.Items.Clear();
        pathButtons.Items.Add(Button("Folder tree", Pictures.Tree(small), null));
        pathButtons.Items.Add(Button("Favourites", Pictures.Star(small), null));
        up = Button("Up one folder", Pictures.Up(small), GoUp);
        pathButtons.Items.Add(up);

        listing = null;
        readNumber++;
        ClearRows();
        list.Columns.Clear();
        list.Columns.Add("Name");
        list.Columns.Add("Size", scale(77), HorizontalAlignment.Right);
        list.Columns.Add("Date Modified", scale(132));
        if (server) list.Columns.Add("Attrib", scale(52));
        FitNameColumn();
        pathBox.Enabled = !server;
        up.Enabled = !server;
        if (server)
        {
            pathBox.Text = "";
            totals.Set("0 Files, 0 Folders, 0 Total (0 bytes)", "Not connected");
        }
        else
        {
            totals.Set("", "Local Browser");
            if (IsHandleCreated) Open(current);
        }
    }

    // ---- opening folders ----

    public void GoUp()
    {
        if (serverSide || Folders.Parent(current) is not string parent) return;
        Open(parent, select: current);
    }

    public void Reload() { if (!serverSide) Open(current); }

    /// <summary>Opens what was typed or picked. A bad path is noted in the log and the panel stays put.</summary>
    public async void Open(string typed, string? select = null)
    {
        if (serverSide) return;
        var number = ++readNumber; // a newer request makes this one out of date
        var from = current;
        try
        {
            var (path, found) = await Task.Run(() =>
            {
                var full = Folders.Resolve(typed, from);
                var result = Folders.Read(full);
                Folders.Sort(result.Entries, sortBy, descending);
                return (full, result);
            });
            if (number != readNumber || IsDisposed) return;

            var same = listing != null && path == current;
            var keepSelected = same ? SelectedPaths() : [];
            var keepFocus = select ?? (same ? PathAt(list.FocusedItem?.Index ?? -1) : null);
            var keepTop = same && listing!.Entries.Count > 0 ? list.TopItem?.Index ?? 0 : 0;
            current = path;
            ShowListing(found, keepSelected, keepFocus, keepTop);
            pathBox.Text = path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            if (number != readNumber || IsDisposed) return;
            pathBox.Text = current;
            var reason = e switch
            {
                UnauthorizedAccessException => "Windows does not allow it",
                DirectoryNotFoundException or FileNotFoundException => "it was not found",
                _ => e.Message,
            };
            log.Write($"Cannot open {typed}: {reason}", LogKind.Problem);
        }
    }

    void OpenFocused()
    {
        var index = list.FocusedItem?.Index ?? -1;
        if (index < 0) return;
        if (HasParentRow && index == 0) { GoUp(); return; }
        if (EntryAt(index) is { IsFolder: true } folder) Open(folder.FullPath);
    }

    // ---- rows ----

    bool HasParentRow => listing != null && listing.Path != Folders.ThisPc;
    int Offset => HasParentRow ? 1 : 0;

    Entry? EntryAt(int index)
    {
        index -= Offset;
        return listing != null && index >= 0 && index < listing.Entries.Count ? listing.Entries[index] : null;
    }

    string? PathAt(int index) => EntryAt(index)?.FullPath;
    HashSet<string> SelectedPaths() => list.SelectedIndices.Cast<int>().Select(PathAt).OfType<string>().ToHashSet();

    void ClearRows()
    {
        list.SelectedIndices.Clear();
        list.VirtualListSize = 0;
    }

    void ShowListing(Listing found, HashSet<string> selected, string? focus, int top)
    {
        list.BeginUpdate();
        ClearRows();
        listing = found;
        PrepareIcons();
        var count = found.Entries.Count + Offset;
        list.VirtualListSize = count;
        var focusIndex = 0;
        for (var i = Offset; i < count; i++)
        {
            var path = PathAt(i)!;
            if (selected.Contains(path)) list.SelectedIndices.Add(i);
            if (focus != null && path.Equals(focus, StringComparison.OrdinalIgnoreCase)) focusIndex = i;
        }
        list.EndUpdate();
        if (count > 0)
        {
            if (top > 0 && top < count) list.TopItem = list.Items[top];
            if (selected.Count == 0) list.SelectedIndices.Add(focusIndex);
            list.FocusedItem = list.Items[focusIndex];
            if (top == 0) list.EnsureVisible(focusIndex);
        }
        Native.ShowSortArrow(list, (int)sortBy, descending);
        FitNameColumn();
        list.Invalidate();
        totals.Set(Display.Totals(found), "Local Browser");
    }

    ListViewItem MakeRow(int index)
    {
        if (HasParentRow && index == 0) return new ListViewItem(["Parent Directory", "", "", ""], iconNumbers["parent"]);
        if (EntryAt(index) is not Entry entry) return new ListViewItem(["", "", "", ""]);
        return new ListViewItem([entry.Name, entry.IsFolder ? "" : Display.Size(entry.Size), Display.Date(entry.Modified), ""], IconFor(entry));
    }

    // Rows made on demand must name their icon by number; a name is ignored.
    readonly Dictionary<string, int> iconNumbers = [];

    int AddIcon(string key, Bitmap? picture)
    {
        // Icons are 2 taller than they are wide, which gives the rows a little space.
        // Not disposed here: the image list may not copy it until it is first drawn.
        var padded = new Bitmap(icons.ImageSize.Width, icons.ImageSize.Height);
        if (picture != null)
        {
            using var g = Graphics.FromImage(padded);
            g.DrawImage(picture, 0, (padded.Height - padded.Width) / 2, padded.Width, padded.Width);
            picture.Dispose();
        }
        icons.Images.Add(padded);
        return iconNumbers[key] = icons.Images.Count - 1;
    }

    string IconKey(Entry entry) =>
        listing!.Path == Folders.ThisPc ? entry.FullPath : entry.IsFolder ? "folder" : "." + Path.GetExtension(entry.Name).ToLowerInvariant();

    int IconFor(Entry entry) => iconNumbers.GetValueOrDefault(IconKey(entry), -1);

    /// <summary>Gets one icon per kind of file before drawing, so drawing never waits for Windows.</summary>
    void PrepareIcons()
    {
        var drives = listing!.Path == Folders.ThisPc;
        foreach (var entry in listing.Entries)
        {
            var key = IconKey(entry);
            if (iconNumbers.ContainsKey(key)) continue;
            var sample = drives ? entry.FullPath : entry.IsFolder ? "folder" : "file" + Path.GetExtension(entry.Name);
            AddIcon(key, Native.FileIcon(sample, entry.IsFolder));
        }
    }

    int FindByTyping(string text, int start)
    {
        if (listing == null) return -1;
        var count = listing.Entries.Count;
        for (var i = 0; i < count; i++)
        {
            var at = (Math.Max(0, start - Offset) + i) % count;
            if (listing.Entries[at].Name.StartsWith(text, StringComparison.CurrentCultureIgnoreCase)) return at + Offset;
        }
        return -1;
    }

    void SortByColumn(int column)
    {
        if (listing == null || column > (int)SortBy.Date) return;
        var chosen = (SortBy)column;
        descending = chosen == sortBy && !descending;
        sortBy = chosen;
        var selected = SelectedPaths();
        var focus = PathAt(list.FocusedItem?.Index ?? -1);
        Folders.Sort(listing.Entries, sortBy, descending);
        ShowListing(listing, selected, focus, 0);
    }

    bool fitting;
    void FitNameColumn()
    {
        if (fitting || list.Columns.Count == 0) return;
        fitting = true;
        var others = list.Columns.Cast<ColumnHeader>().Skip(1).Sum(c => c.Width);
        var width = Math.Max(scale(120), list.ClientSize.Width - others - scale(2));
        if (list.Columns[0].Width != width) list.Columns[0].Width = width;
        fitting = false;
    }

    // ---- keys and path box ----

    void ListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Modifiers != Keys.None) return;
        if (e.KeyCode == Keys.Enter) OpenFocused();
        else if (e.KeyCode == Keys.Back) GoUp();
        else return;
        e.Handled = e.SuppressKeyPress = true;
    }

    void PathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            pathBox.DroppedDown = false;
            Open(pathBox.Text);
            FocusList();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            pathBox.Text = current;
            FocusList();
        }
        else return;
        e.Handled = e.SuppressKeyPress = true;
    }

    void FillPathMenu()
    {
        var text = pathBox.Text;
        pathBox.Items.Clear();
        pathBox.Items.Add(Folders.ThisPc);
        foreach (var drive in Environment.GetLogicalDrives()) pathBox.Items.Add(drive);
        pathBox.Items.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
        pathBox.Items.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        pathBox.Text = text;
    }
}
