namespace ProTransfer;

/// <summary>One side of the window: buttons, path box, file list and totals.</summary>
sealed partial class FilePanel : TableLayoutPanel
{
    readonly Func<int, int> scale;
    readonly LogBox log;
    readonly string side;
    readonly ToolStrip buttons, pathButtons;
    readonly ComboBox pathBox = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
    readonly SmoothList list = new();
    readonly TotalsBar totals = new();
    readonly ImageList icons;
    ToolStripButton? up, disconnect, stop, refresh, pause, transfer;
    ToolStripSplitButton? play;
    bool canTransfer, canStart, queueRunning;

    Listing? listing;
    string localPath = Folders.ThisPc, serverPath = "/";
    bool serverSide;
    ServerSession? session;
    CancellationTokenSource? working;
    SortBy sortBy = SortBy.Name;
    bool descending;
    int readNumber;

    public event EventHandler? Activated;
    /// <summary>Fills the menu under the Connect button each time it opens.</summary>
    public event Action<ToolStripItemCollection>? ConnectMenuOpening;
    /// <summary>A login worked. Carries the site with anything learned on the way.</summary>
    public event Action<Site>? Connected;
    /// <summary>The selected files are to be moved across. True starts straight away, false only queues them.</summary>
    public event Action<bool>? TransferWanted;
    /// <summary>A file on the server to fetch and open on this PC.</summary>
    public event Action<Entry>? ViewWanted;
    /// <summary>A server file to fetch, open in an editor, and send back each time it is saved.</summary>
    public event Action<Entry>? EditWanted;
    public event Action? StartWanted, PauseWanted;
    /// <summary>The folder, the side or the connection has changed.</summary>
    public event Action? StateChanged;
    /// <summary>The panel went from one folder to another because of something done here (not by following the other side).</summary>
    public event Action<string, string>? Moved;

    /// <param name="side">L or R, shown in the log so the two panels can be told apart.</param>
    public FilePanel(Func<int, int> scale, LogBox log, string side)
    {
        this.side = side;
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
        BuildMenu();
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

    public bool IsServerSide => serverSide;

    /// <summary>Swaps this side between the PC and a server. A connection stays open while the PC is on show.</summary>
    public void ShowSide(bool server)
    {
        serverSide = server;
        var big = scale(26);
        var small = scale(16);

        buttons.SuspendLayout();
        buttons.Items.Clear();
        if (server)
        {
            var connect = new ToolStripDropDownButton(Pictures.Connect(big)) { ToolTipText = "Connect", ShowDropDownArrow = false };
            connect.DropDownItems.Add(""); // a menu with nothing in it never opens
            connect.DropDownOpening += (_, _) =>
            {
                connect.DropDownItems.Clear();
                ConnectMenuOpening?.Invoke(connect.DropDownItems);
            };
            buttons.Items.Add(connect);
            buttons.Items.Add(disconnect = Button("Disconnect", Pictures.Disconnect(big), Disconnect));
            buttons.Items.Add(stop = Button("Stop", Pictures.Stop(big), () =>
            {
                working?.Cancel();
                PauseWanted?.Invoke();
            }));
        }
        else
        {
            buttons.Items.Add(new ToolStripLabel("Local Browser") { ForeColor = Color.Gray, Font = new Font("Segoe UI", 11), Padding = new Padding(0, 0, scale(8), 0) });
        }
        buttons.Items.Add(pause = Button("Pause queue", Pictures.Pause(big), () => PauseWanted?.Invoke()));
        buttons.Items.Add(play = new ToolStripSplitButton(Pictures.Play(big)) { ToolTipText = "Start queue" });
        play.ButtonClick += (_, _) => StartWanted?.Invoke();
        buttons.Items.Add(transfer = Button("Transfer selected", Pictures.Transfer(big), () => TransferWanted?.Invoke(true)));
        buttons.Items.Add(refresh = Button("Refresh", Pictures.Refresh(big), Reload));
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
        if (server) list.Columns.Add("Attrib", scale(78));
        FitNameColumn();
        pathBox.Text = "";
        totals.Set(server ? "0 Files, 0 Folders, 0 Total (0 bytes)" : "", PlaceName);
        UpdateButtons();
        StateChanged?.Invoke();
        if (IsHandleCreated && (!server || session != null)) Open(CurrentPath);
    }

    string PlaceName => !serverSide ? "Local Browser" : session?.Site.Name ?? "Not connected";
    string CurrentPath => serverSide ? serverPath : localPath;

    void UpdateButtons()
    {
        pause!.Enabled = queueRunning;
        play!.Enabled = canStart;
        transfer!.Enabled = canTransfer;
        var usable = !serverSide || session != null;
        pathBox.Enabled = up!.Enabled = refresh!.Enabled = usable;
        if (!serverSide) return;
        disconnect!.Enabled = session != null;
        stop!.Enabled = working != null || queueRunning;
    }

    // ---- transfers ----

    /// <summary>The connection being browsed, when this side shows a server.</summary>
    public ServerSession? Session => serverSide ? session : null;
    /// <summary>The session of this side whether or not it is on show.</summary>
    public ServerSession? AnySession => session;
    /// <summary>The folder on show, or null when there is nowhere to put a file.</summary>
    public string? Folder => listing == null || listing.Path == Folders.ThisPc ? null : listing.Path;

    public List<Entry> Selected() => list.SelectedIndices.Cast<int>().Select(EntryAt).OfType<Entry>().ToList();

    public void SetTransferState(bool canTransfer, bool canStart, bool queueRunning)
    {
        if ((this.canTransfer, this.canStart, this.queueRunning) == (canTransfer, canStart, queueRunning)) return;
        (this.canTransfer, this.canStart, this.queueRunning) = (canTransfer, canStart, queueRunning);
        UpdateButtons();
    }

    /// <summary>Shows files that have just arrived in the folder on show, without reading it all again.</summary>
    public void ShowArrivals(bool onServer, IEnumerable<(string Folder, Entry Entry)> arrivals)
    {
        if (onServer != serverSide || listing == null) return;
        var comparison = serverSide ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var here = arrivals.Where(a => a.Folder.Equals(listing.Path, comparison)).Select(a => a.Entry).ToList();
        if (here.Count == 0) return;
        var names = here.Select(e => e.Name).ToHashSet(StringComparer.FromComparison(comparison));
        // A file that replaced one already listed keeps the permissions shown for it, as the transfer does not change them.
        var before = listing.Entries.GroupBy(e => e.Name, StringComparer.FromComparison(comparison)).ToDictionary(g => g.Key, g => g.First().Attributes, StringComparer.FromComparison(comparison));
        var arrived = here.GroupBy(e => e.Name).Select(g => g.Last()).Select(e => e.Attributes.Length == 0 && before.TryGetValue(e.Name, out var kept) ? e with { Attributes = kept } : e);
        var entries = listing.Entries.Where(e => !names.Contains(e.Name)).Concat(arrived).ToList();
        Folders.Sort(entries, sortBy, descending);
        var focus = PathAt(list.FocusedItem?.Index ?? -1);
        var top = list.VirtualListSize > 0 ? list.TopItem?.Index ?? 0 : 0;
        ShowListing(listing with { Entries = entries }, SelectedPaths(), focus, Math.Max(top, 1), keepSelection: true);
    }

    // ---- servers ----

    void Log(string text, LogKind kind) => log.Write($"[{side}] {text}", kind);

    public void Connect(Site site) => Connect(site, null);

    /// <summary>
    /// Logs in, trying again after the site's retry delay as many times as its retry count allows.
    /// <paramref name="folder"/> is where to carry on after a dropped connection; it is null for a fresh visit.
    /// </summary>
    public async void Connect(Site site, string? folder)
    {
        if (Secret.Decrypt(site.EncryptedPassword) is not string password)
        {
            Log($"The saved password for {site.Name} cannot be read on this PC. Type it again in Site Manager", LogKind.Problem);
            return;
        }
        Disconnect();
        if (!serverSide) ShowSide(server: true);
        totals.Set("0 Files, 0 Folders, 0 Total (0 bytes)", $"Connecting to {site.Name}");

        using var stopper = StartWork();
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                var fresh = new ServerSession(site, password, Log, AskAboutCertificate);
                fresh.Lost += reason => { if (IsHandleCreated) BeginInvoke(() => LostConnection(fresh, reason)); };
                session = fresh;
                serverPath = "/";
                try
                {
                    await Task.Run(() => fresh.Connect(stopper.Token));
                    var wanted = folder ?? site.RemotePath;
                    Listing found;
                    try { found = await Task.Run(() => fresh.List(wanted, stopper.Token)); }
                    catch (ServerException e) when (!e.Lost && wanted.Length > 0)
                    {
                        found = await Task.Run(() => fresh.List("", stopper.Token)); // the folder has gone
                    }
                    if (session != fresh) return;
                    serverPath = found.Path;
                    if (serverSide)
                    {
                        readNumber++;
                        Folders.Sort(found.Entries, sortBy, descending);
                        ShowListing(found, [], null, 0);
                        pathBox.Text = serverPath;
                    }
                    if (folder == null) Connected?.Invoke(fresh.Site);
                    return;
                }
                catch (ServerException e) when (e.Lost && !e.Hopeless && attempt <= site.RetryCount && session == fresh)
                {
                    var delay = Math.Max(1, site.RetryDelay);
                    Log($"{e.Message}. Trying again in {ServerException.Seconds(delay)} ({attempt} of {site.RetryCount})", LogKind.Problem);
                    fresh.Dispose();
                    totals.Set("0 Files, 0 Folders, 0 Total (0 bytes)", $"Connecting to {site.Name}");
                    await Task.Delay(TimeSpan.FromSeconds(delay), stopper.Token);
                }
                catch (OperationCanceledException) { LostConnection(fresh, "Stopped", connectAgain: false); return; }
                catch (ServerException e) { LostConnection(fresh, e.Message, connectAgain: false); return; }
            }
        }
        catch (OperationCanceledException) { if (session is ServerSession waiting) LostConnection(waiting, "Stopped", connectAgain: false); }
        finally { EndWork(stopper); }
    }

    CancellationTokenSource StartWork()
    {
        working?.Cancel();
        working = new CancellationTokenSource();
        UpdateButtons();
        return working;
    }

    void EndWork(CancellationTokenSource mine)
    {
        if (working == mine) working = null;
        if (!IsDisposed) UpdateButtons();
    }

    CertificateAnswer AskAboutCertificate(CertificateQuestion question) =>
        IsHandleCreated && !IsDisposed ? Invoke(() => CertificateWindow.Ask(FindForm()!, question)) : CertificateAnswer.Refuse;

    public void Disconnect()
    {
        if (session is not ServerSession old) return;
        working?.Cancel();
        _ = Task.Run(old.Disconnect);
        ClearServer();
    }

    /// <param name="connectAgain">The connection dropped by itself, so it is made again and this side carries on where it was.</param>
    void LostConnection(ServerSession which, string reason, bool connectAgain = true)
    {
        if (session != which) return;
        var (site, folder) = (which.SiteForMore, serverPath);
        which.Dispose();
        if (connectAgain && site.RetryCount > 0)
        {
            Log($"{reason}. Connecting again", LogKind.Problem);
            session = null;
            Connect(site, folder);
            return;
        }
        Log(reason, LogKind.Problem);
        ClearServer();
    }

    void ClearServer()
    {
        session = null;
        if (!serverSide || IsDisposed) return;
        listing = null;
        readNumber++;
        ClearRows();
        pathBox.Text = "";
        totals.Set("0 Files, 0 Folders, 0 Total (0 bytes)", PlaceName);
        UpdateButtons();
        StateChanged?.Invoke();
    }

    /// <summary>Says goodbye to the server properly when the program closes, without making anyone wait long.</summary>
    public void Shut()
    {
        if (session is not ServerSession old) return;
        session = null;
        Task.Run(old.Disconnect).Wait(1500);
    }

    /// <summary>Where this side opens when it next shows the PC.</summary>
    public void SetLocalFolder(string path)
    {
        if (serverSide) localPath = path;
        else Open(path);
    }

    // ---- opening folders ----

    string? ParentPath => serverSide ? ServerPath.Parent(serverPath) : Folders.Parent(localPath);

    public void GoUp()
    {
        if (ParentPath is string parent) Open(parent, select: CurrentPath);
    }

    public void Reload() => Open(CurrentPath);

    async Task<Listing> Read(string typed, string from, ServerSession? server, CancellationToken stopping)
    {
        var found = server != null
            ? await server.List(ServerPath.Resolve(typed, from), stopping)
            : Folders.Read(Folders.Resolve(typed, from));
        Folders.Sort(found.Entries, sortBy, descending);
        return found;
    }

    /// <summary>Opens what was typed or picked. A bad path is noted in the log and the panel stays put.</summary>
    public void Open(string typed, string? select = null) => Open(typed, select, quiet: false);

    /// <summary>Goes to a folder to keep in step with the other side, without telling the other side about it.</summary>
    public void Follow(string path) => Open(path, null, quiet: true);

    public void FollowUp()
    {
        if (ParentPath is string parent) Open(parent, CurrentPath, quiet: true);
    }

    /// <summary>The folder's own name and the folder it sits in, for this side's kind of path.</summary>
    public (string Parent, string Name)? Split(string path)
    {
        if (serverSide) return ServerPath.Parent(path) is string up ? (up, ServerPath.Split(path).Name) : null;
        return Folders.Parent(path) is string local ? (local, Path.GetFileName(path.TrimEnd('\\'))) : null;
    }

    public string Join(string folder, string name) => serverSide ? ServerPath.Join(folder, name) : Path.Combine(folder, name);

    async void Open(string typed, string? select, bool quiet)
    {
        var server = serverSide ? session : null;
        if (serverSide && server == null) return;
        var number = ++readNumber; // a newer request makes this one out of date
        var from = CurrentPath;
        using var stopper = server != null && working == null ? StartWork() : new CancellationTokenSource();
        try
        {
            var found = await Task.Run(() => Read(typed, from, server, stopper.Token));
            if (number != readNumber || IsDisposed) return;

            var same = listing != null && found.Path == from;
            var keepSelected = same ? SelectedPaths() : [];
            var keepFocus = select ?? (same ? PathAt(list.FocusedItem?.Index ?? -1) : null);
            var keepTop = same && listing!.Entries.Count > 0 ? list.TopItem?.Index ?? 0 : 0;
            if (serverSide) serverPath = found.Path;
            else localPath = found.Path;
            ShowListing(found, keepSelected, keepFocus, keepTop);
            pathBox.Text = found.Path;
            if (!quiet && !same && from.Length > 0) Moved?.Invoke(from, found.Path);
        }
        catch (OperationCanceledException) { if (server != null) LostConnection(server, "Stopped, so the connection was closed", connectAgain: false); }
        catch (ServerException e) when (e.Lost) { LostConnection(server!, e.Message); }
        catch (Exception e) when (e is ServerException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            if (number != readNumber || IsDisposed) return;
            pathBox.Text = CurrentPath;
            var reason = e switch
            {
                UnauthorizedAccessException => "Windows does not allow it",
                DirectoryNotFoundException or FileNotFoundException => "it was not found",
                _ => e.Message,
            };
            if (server != null) Log($"Cannot open {typed}: {reason}", LogKind.Problem);
            else log.Write($"Cannot open {typed}: {reason}", LogKind.Problem);
        }
        finally { EndWork(stopper); }
    }

    void OpenFocused()
    {
        var index = list.FocusedItem?.Index ?? -1;
        if (index < 0) return;
        if (HasParentRow && index == 0) { GoUp(); return; }
        if (EntryAt(index) is not Entry entry) return;
        if (entry.IsFolder) Open(entry.FullPath);
        else if (canTransfer) TransferWanted?.Invoke(true);
    }

    // ---- rows ----

    bool HasParentRow => listing != null && ParentPath != null;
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

    void ShowListing(Listing found, HashSet<string> selected, string? focus, int top, bool keepSelection = false)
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
            if (selected.Count == 0 && !keepSelection) list.SelectedIndices.Add(focusIndex);
            list.FocusedItem = list.Items[focusIndex];
            if (top == 0) list.EnsureVisible(focusIndex);
        }
        Native.ShowSortArrow(list, (int)sortBy, descending);
        FitNameColumn();
        list.Invalidate();
        totals.Set(Display.Totals(found), PlaceName);
        StateChanged?.Invoke();
    }

    ListViewItem MakeRow(int index)
    {
        if (HasParentRow && index == 0) return new ListViewItem(["Parent Directory", "", "", ""], iconNumbers["parent"]);
        if (EntryAt(index) is not Entry entry) return new ListViewItem(["", "", "", ""]);
        return new ListViewItem([entry.Name, entry.IsFolder ? "" : Display.Size(entry.Size), Display.Date(entry.Modified), entry.Attributes], IconFor(entry));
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
        if (RunShortcut(e.KeyData)) { e.Handled = e.SuppressKeyPress = true; return; }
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
            pathBox.Text = CurrentPath;
            FocusList();
        }
        else return;
        e.Handled = e.SuppressKeyPress = true;
    }

    void FillPathMenu()
    {
        var text = pathBox.Text;
        pathBox.Items.Clear();
        if (serverSide)
        {
            for (string? path = serverPath; path != null; path = ServerPath.Parent(path)) pathBox.Items.Insert(0, path);
            pathBox.Text = text;
            return;
        }
        pathBox.Items.Add(Folders.ThisPc);
        foreach (var drive in Environment.GetLogicalDrives()) pathBox.Items.Add(drive);
        pathBox.Items.Add(Environment.GetFolderPath(Environment.SpecialFolder.Desktop));
        pathBox.Items.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        pathBox.Text = text;
    }
}
