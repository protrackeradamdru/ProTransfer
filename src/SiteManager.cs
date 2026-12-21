namespace ProTransfer;

/// <summary>The Site Manager window: the site list on the left, the settings on the right.</summary>
sealed class SiteManager : Form
{
    public static readonly string[] ConnectionNames = ["FTP", "FTP using explicit TLS", "FTP using implicit TLS", "SFTP over SSH"];

    readonly SiteStore store;
    readonly Func<int, int> scale;

    readonly TextBox search = new() { PlaceholderText = "Search...", Dock = DockStyle.Fill };
    readonly TreeView tree = new() { Dock = DockStyle.Fill, HideSelection = false, LabelEdit = true, BorderStyle = BorderStyle.None, ShowRootLines = true };
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly Button delete, apply, connect, close;

    readonly TextBox name = new(), address = new(), user = new(), remotePath = new(), localPath = new();
    readonly TextBox password = new() { UseSystemPasswordChar = true };
    readonly TextBox notes = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
    readonly TextBox commands = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, WordWrap = false };
    readonly ComboBox connection = Choice(ConnectionNames), login = Choice("Normal", "Anonymous"), timeZone = Choice();
    readonly ComboBox encoding = Choice("Automatic", "UTF-8", "Western European"), dataMode = Choice("Automatic", "Passive", "Active"), whenExists = Choice("Ask", "Skip", "Overwrite", "Resume");
    readonly NumericUpDown port = Number(1, 65535), retryDelay = Number(1, 600), retryCount = Number(0, 999), threads = Number(1, 20);
    readonly CheckBox keepAlive = Tick("Send anti-idle keepalives"), siteIp = Tick("Use site IP for passive mode connections");

    Site? shown;
    bool filling, passwordTyped;

    public SiteManager(SiteStore store, Func<int, int> scale)
    {
        this.store = store;
        this.scale = scale;
        Text = "Site Manager";
        Font = new Font("Segoe UI", 9);
        Icon = Pictures.Window();
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ClientSize = new Size(S(900), S(510));
        MinimumSize = new Size(S(800), S(510));

        timeZone.Items.Add("Work it out automatically");
        for (var hours = -12; hours <= 14; hours++) timeZone.Items.Add(hours == 0 ? "UTC" : $"UTC{hours:+0;-0}");

        var newSite = Push("New Site", AddSite);
        var newGroup = Push("New Group", AddGroup);
        delete = Push("Delete", DeleteSelected);
        apply = Push("Apply", () => Apply());
        connect = Push("Connect", ConnectToShown);
        close = Push("Close", Close);
        CancelButton = close;

        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = S(42), ColumnCount = 7, Padding = new Padding(S(5), S(4), S(5), S(4)) };
        Button?[] order = [newSite, newGroup, delete, null, apply, connect, close];
        for (var i = 0; i < order.Length; i++)
        {
            bottom.ColumnStyles.Add(order[i] == null ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            if (order[i] is Button button) bottom.Controls.Add(button, i, 0);
        }

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(S(6), S(6), S(6), 0) };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.Controls.Add(MakeListSide(), 0, 0);
        body.Controls.Add(tabs, 1, 0);
        MakeTabs();

        Controls.Add(body);
        Controls.Add(bottom);
        WatchForChanges(tabs);
        password.TextChanged += (_, _) => { if (!filling) passwordTyped = true; };
        connection.SelectedIndexChanged += (_, _) => ConnectionChanged();
        login.SelectedIndexChanged += (_, _) => LoginChanged();

        search.TextChanged += (_, _) => FillTree();
        tree.BeforeSelect += (_, e) => e.Cancel = !filling && !FinishEditing();
        tree.AfterSelect += (_, _) => { if (!filling) ShowSelected(); };
        tree.BeforeLabelEdit += (_, e) => e.CancelEdit = e.Node?.Tag == store.Root;
        tree.AfterLabelEdit += Renamed;
        FormClosing += (_, e) => e.Cancel = !FinishEditing();

        FillTree();
        ShowSelected();
    }

    int S(int size) => scale(size);

    // ---- building the window ----

    static ComboBox Choice(params string[] items)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        box.Items.AddRange(items);
        return box;
    }

    static NumericUpDown Number(int least, int most) => new() { Minimum = least, Maximum = most };
    static CheckBox Tick(string text) => new() { Text = text, AutoSize = true };

    Button Push(string text, Action click)
    {
        var button = new Button { Text = text, MinimumSize = new Size(S(80), S(27)), Margin = new Padding(S(3)), AutoSize = true };
        button.Click += (_, _) => click();
        return button;
    }

    Panel MakeListSide()
    {
        var icons = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(S(16), S(16)) };
        icons.Images.Add(Native.FileIcon("folder", true) ?? new Bitmap(S(16), S(16)));
        icons.Images.Add(Pictures.Monitor(S(16)));
        tree.ImageList = icons;
        tree.ItemHeight = S(19);

        var title = new Label
        {
            Text = "Site List", Dock = DockStyle.Top, Height = S(28), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(S(5), 0, 0, 0),
            Font = new Font(Font, FontStyle.Bold), BackColor = Color.FromArgb(205, 222, 235),
        };
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(31), ColumnCount = 2, BackColor = Color.White };
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(27)));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.Controls.Add(new PictureBox { Image = Pictures.Magnifier(S(16)), Size = new Size(S(18), S(18)), Margin = new Padding(S(5), S(5), 0, 0) }, 0, 0);
        searchRow.Controls.Add(search, 1, 0);

        var side = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, Margin = new Padding(0, 0, S(6), S(3)) };
        side.Controls.Add(tree);
        side.Controls.Add(searchRow);
        side.Controls.Add(title);
        return side;
    }

    void MakeTabs()
    {
        var general = Page("General", S(108));
        Row(general, "Site name:", name);
        Row(general, "Connection type:", connection);
        port.Width = S(62);
        Row(general, "Address:", Beside(address, new Label { Text = "Port:", AutoSize = true, Margin = new Padding(S(6), S(6), 0, 0) }, port));
        Row(general, "Login type:", login);
        Row(general, "User name:", user);
        Row(general, "Password:", password);
        Row(general, "Remote path:", remotePath);
        var browse = new Button { Image = Native.FileIcon("folder", true), Size = new Size(S(32), S(25)), Margin = new Padding(S(4), S(1), 0, 0), AccessibleName = "Choose folder" };
        browse.Click += (_, _) => ChooseLocalPath();
        Row(general, "Local path:", Beside(localPath, browse));
        Row(general, "Time zone:", timeZone);
        Row(general, "Notes:", notes, fill: true);

        var options = Page("Options", S(130));
        Heading(options, "Options");
        Wide(options, keepAlive);
        Heading(options, "Character Encoding");
        Wide(options, encoding);

        var connecting = Page("Connection", S(130));
        Heading(connecting, "Connection");
        Row(connecting, "Retry delay:", WithUnit(retryDelay, "seconds"));
        Row(connecting, "Retry count:", WithUnit(retryCount, "times"));
        Heading(connecting, "Perform These Commands After Login");
        Wide(connecting, commands, fill: true);

        var transfer = Page("Transfer", S(130));
        Heading(transfer, "Transfers At Once");
        Row(transfer, "Threads:", WithUnit(threads, ""));
        Heading(transfer, "When A File Already Exists");
        Wide(transfer, whenExists);

        var ftp = Page("FTP", S(130));
        Heading(ftp, "Data Connection Mode");
        Wide(ftp, dataMode);
        Heading(ftp, "Options");
        Wide(ftp, siteIp);

        // Spare room goes to the bottom, so short tabs stay at the top.
        foreach (var page in new[] { options, transfer, ftp }) Wide(page, new Panel { Size = Size.Empty }, fill: true);
    }

    TableLayoutPanel Page(string title, int labelWidth)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(S(6), S(6), S(8), S(6)) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var page = new TabPage(title) { UseVisualStyleBackColor = true };
        page.Controls.Add(table);
        tabs.TabPages.Add(page);
        return table;
    }

    void Row(TableLayoutPanel table, string label, Control control, bool fill = false)
    {
        var row = NextRow(table, fill);
        table.Controls.Add(new Label { Text = label, Dock = DockStyle.Top, Height = S(25), TextAlign = ContentAlignment.MiddleRight }, 0, row);
        control.Dock = DockStyle.Fill;
        if (control is not TableLayoutPanel) control.Margin = new Padding(S(3), S(2), S(3), S(2));
        control.AccessibleName ??= label.TrimEnd(':');
        table.Controls.Add(control, 1, row);
    }

    void Wide(TableLayoutPanel table, Control control, bool fill = false)
    {
        var row = NextRow(table, fill);
        control.Dock = DockStyle.Fill;
        control.Margin = new Padding(S(3), S(3), S(3), S(3));
        table.Controls.Add(control, 0, row);
        table.SetColumnSpan(control, 2);
    }

    void Heading(TableLayoutPanel table, string text) =>
        Wide(table, new Label { Text = text, Height = S(25), Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(20, 30, 130), TextAlign = ContentAlignment.BottomLeft });

    int NextRow(TableLayoutPanel table, bool fill)
    {
        table.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        return table.RowCount++;
    }

    /// <summary>The first control stretches; the rest sit to its right.</summary>
    TableLayoutPanel Beside(Control main, params Control[] others)
    {
        var table = new TableLayoutPanel { ColumnCount = others.Length + 1, RowCount = 1, AutoSize = true, Margin = Padding.Empty };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        main.Dock = DockStyle.Fill;
        main.Margin = new Padding(S(3), S(2), 0, S(2));
        table.Controls.Add(main, 0, 0);
        for (var i = 0; i < others.Length; i++)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.Controls.Add(others[i], i + 1, 0);
        }
        return table;
    }

    FlowLayoutPanel WithUnit(NumericUpDown number, string unit)
    {
        number.Width = S(60);
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        row.Controls.Add(number);
        row.Controls.Add(new Label { Text = unit, AutoSize = true, Margin = new Padding(S(3), S(6), 0, 0) });
        return row;
    }

    void WatchForChanges(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            switch (control)
            {
                case TextBox or NumericUpDown: control.TextChanged += (_, _) => Changed(); break;
                case ComboBox box: box.SelectedIndexChanged += (_, _) => Changed(); break;
                case CheckBox box: box.CheckedChanged += (_, _) => Changed(); break;
                default: WatchForChanges(control); break;
            }
        }
    }

    // ---- the list ----

    void FillTree()
    {
        if (!filling && !FinishEditing()) return;
        var keep = tree.SelectedNode?.Tag;
        filling = true;
        tree.BeginUpdate();
        tree.Nodes.Clear();
        var words = search.Text.Trim();
        var root = MakeGroup(store.Root, words)!;
        tree.Nodes.Add(root);
        tree.ExpandAll();
        tree.SelectedNode = All(root).FirstOrDefault(n => Same(n.Tag, keep)) ?? root;
        tree.EndUpdate();
        filling = false;
        ShowSelected();
    }

    static bool Same(object? a, object? b) => a is Site x && b is Site y ? x.Id == y.Id : ReferenceEquals(a, b);
    static IEnumerable<TreeNode> All(TreeNode node) => node.Nodes.Cast<TreeNode>().SelectMany(All).Prepend(node);

    /// <summary>Null when a search is on and nothing inside matches.</summary>
    TreeNode? MakeGroup(SiteGroup group, string words)
    {
        var groupMatches = words.Length == 0 || (group != store.Root && Has(group.Name));
        var inner = groupMatches ? "" : words;
        var node = new TreeNode(group.Name, 0, 0) { Tag = group };
        foreach (var child in group.Groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
            if (MakeGroup(child, inner) is TreeNode found) node.Nodes.Add(found);
        foreach (var site in group.Sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            if (groupMatches || Has(site.Name) || Has(site.Address)) node.Nodes.Add(new TreeNode(site.Name, 1, 1) { Tag = site });
        return groupMatches || node.Nodes.Count > 0 || group == store.Root ? node : null;

        bool Has(string text) => text.Contains(words, StringComparison.CurrentCultureIgnoreCase);
    }

    SiteGroup GroupOf(TreeNode? node) => (node?.Tag as SiteGroup) ?? (node?.Parent?.Tag as SiteGroup) ?? store.Root;

    void SelectTag(object tag)
    {
        if (All(tree.Nodes[0]).FirstOrDefault(n => Same(n.Tag, tag)) is not TreeNode node) return;
        tree.SelectedNode = node;
        node.EnsureVisible();
    }

    void AddSite()
    {
        if (!FinishEditing()) return;
        var group = GroupOf(tree.SelectedNode);
        var site = new Site();
        group.Sites.Add(site);
        if (!Save()) { group.Sites.Remove(site); return; }
        ClearSearch();
        SelectTag(site);
        tabs.SelectedIndex = 0;
        name.Focus();
        name.SelectAll();
    }

    void AddGroup()
    {
        if (!FinishEditing()) return;
        var parent = GroupOf(tree.SelectedNode);
        var group = new SiteGroup();
        parent.Groups.Add(group);
        if (!Save()) { parent.Groups.Remove(group); return; }
        ClearSearch();
        SelectTag(group);
        tree.Focus();
        tree.SelectedNode?.BeginEdit();
    }

    void ClearSearch()
    {
        if (search.TextLength > 0) search.Clear(); // this refills the list
        else FillTree();
    }

    void DeleteSelected()
    {
        if (tree.SelectedNode is not { Parent: TreeNode parentNode } node) return;
        var parent = (SiteGroup)parentNode.Tag!;
        var count = node.Tag is SiteGroup g ? g.CountSites() : 0;
        var question = count == 0 ? $"Delete {node.Text}?" : $"Delete {node.Text} and the {count} site{(count == 1 ? "" : "s")} in it?";
        if (SettingsStore.Now.AskDeleteSite && MessageBox.Show(this, question, "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.None, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        Action undo;
        if (node.Tag is Site site)
        {
            var at = parent.Sites.FindIndex(s => s.Id == site.Id);
            var removed = parent.Sites[at];
            parent.Sites.RemoveAt(at);
            undo = () => parent.Sites.Insert(at, removed);
        }
        else
        {
            var group = (SiteGroup)node.Tag!;
            parent.Groups.Remove(group);
            undo = () => parent.Groups.Add(group);
        }
        if (!Save()) { undo(); return; }
        shown = null; // nothing left to save for it
        FillTree();
        SelectTag(parent);
    }

    void Renamed(object? sender, NodeLabelEditEventArgs e)
    {
        e.CancelEdit = true; // the list is refilled below, in its new order
        var text = e.Label?.Trim();
        if (string.IsNullOrEmpty(text) || e.Node?.Tag is not object tag) return;
        BeginInvoke(() =>
        {
            if (tag is SiteGroup group)
            {
                var before = group.Name;
                group.Name = text;
                if (!Save()) group.Name = before;
                FillTree();
            }
            else if (tag is Site site && shown?.Id == site.Id)
            {
                name.Text = text;
                Apply();
            }
        });
    }

    // ---- the settings ----

    void ShowSelected()
    {
        shown = tree.SelectedNode?.Tag as Site;
        var site = shown ?? new Site { Name = "" };
        filling = true;
        name.Text = site.Name;
        connection.SelectedIndex = (int)site.Connection;
        address.Text = site.Address;
        port.Value = Math.Clamp(site.Port, 1, 65535);
        login.SelectedIndex = (int)site.Login;
        user.Text = site.UserName;
        password.Text = Secret.Decrypt(site.EncryptedPassword) ?? "";
        remotePath.Text = site.RemotePath;
        localPath.Text = site.LocalPath;
        timeZone.SelectedIndex = site.TimeOffset is int minutes ? Math.Clamp(minutes / 60 + 13, 1, timeZone.Items.Count - 1) : 0;
        notes.Text = site.Notes;
        keepAlive.Checked = site.KeepAlive;
        encoding.SelectedIndex = (int)site.Encoding;
        retryDelay.Value = Math.Clamp(site.RetryDelay, 1, 600);
        retryCount.Value = Math.Clamp(site.RetryCount, 0, 999);
        commands.Text = site.CommandsAfterLogin;
        threads.Value = Math.Clamp(site.Threads, 1, 20);
        dataMode.SelectedIndex = (int)site.DataMode;
        whenExists.SelectedIndex = (int)site.WhenExists;
        siteIp.Checked = site.UseSiteIpForPassive;
        lastConnection = site.Connection;
        passwordTyped = false;
        filling = false;

        foreach (TabPage page in tabs.TabPages) page.Controls[0].Enabled = shown != null;
        delete.Enabled = tree.SelectedNode?.Parent != null;
        LoginChanged();
        Changed();
    }

    Site ReadSettings(Site site) => site with
    {
        Name = name.Text.Trim().Length > 0 ? name.Text.Trim() : site.Name,
        Connection = (ConnectionType)connection.SelectedIndex,
        Address = address.Text.Trim(),
        Port = Typed(port),
        Login = (LoginType)login.SelectedIndex,
        UserName = user.Text.Trim(),
        RemotePath = remotePath.Text.Trim(),
        LocalPath = localPath.Text.Trim(),
        TimeOffset = timeZone.SelectedIndex <= 0 ? null : (timeZone.SelectedIndex - 13) * 60,
        Notes = notes.Text,
        KeepAlive = keepAlive.Checked,
        Encoding = (TextEncoding)encoding.SelectedIndex,
        RetryDelay = Typed(retryDelay),
        RetryCount = Typed(retryCount),
        CommandsAfterLogin = commands.Text,
        Threads = Typed(threads),
        DataMode = (DataMode)dataMode.SelectedIndex,
        WhenExists = (WhenExists)whenExists.SelectedIndex,
        UseSiteIpForPassive = siteIp.Checked,
    };

    /// <summary>Reads a number box without touching it. Reading its Value would rewrite the text while it is being typed.</summary>
    static int Typed(NumericUpDown box) =>
        int.TryParse(box.Text, out var number) ? (int)Math.Clamp(number, box.Minimum, box.Maximum) : -1;

    bool HasChanges => shown != null && (passwordTyped || ReadSettings(shown) != shown);

    void Changed()
    {
        if (filling) return;
        apply.Enabled = HasChanges;
        connect.Enabled = shown != null && address.Text.Trim().Length > 0;
    }

    /// <summary>Set when the window was closed with Connect.</summary>
    public Site? ToConnect { get; private set; }

    void ConnectToShown()
    {
        if (shown == null || !Apply()) return;
        ToConnect = shown;
        Close();
    }

    ConnectionType lastConnection;

    /// <summary>Moves the port to the usual one, unless it was set to something special.</summary>
    void ConnectionChanged()
    {
        if (filling) return;
        var now = (ConnectionType)connection.SelectedIndex;
        if (ProTransfer.Site.IsUsualPort(port.Value)) port.Value = ProTransfer.Site.UsualPort(now);
        lastConnection = now;
    }

    void LoginChanged() => user.Enabled = password.Enabled = login.SelectedIndex == (int)LoginType.Normal;

    void ChooseLocalPath()
    {
        using var dialog = new FolderBrowserDialog { InitialDirectory = Directory.Exists(localPath.Text) ? localPath.Text : "" };
        if (dialog.ShowDialog(this) == DialogResult.OK) localPath.Text = dialog.SelectedPath;
    }

    /// <summary>Saves the settings on show. False when they could not be saved.</summary>
    bool Apply()
    {
        foreach (var box in new[] { port, retryDelay, retryCount, threads }) _ = box.Value; // settles half-typed numbers
        if (shown == null || !HasChanges) return true;
        var changed = ReadSettings(shown);
        if (passwordTyped) changed = changed with { EncryptedPassword = Secret.Encrypt(password.Text) };
        var node = All(tree.Nodes[0]).First(n => Same(n.Tag, changed));
        var group = GroupOf(node.Parent);
        var at = group.Sites.FindIndex(s => s.Id == changed.Id);
        var before = group.Sites[at];
        group.Sites[at] = changed;
        if (!Save()) { group.Sites[at] = before; return false; }
        shown = changed;
        node.Tag = changed;
        node.Text = changed.Name;
        passwordTyped = false;
        if (name.Text != changed.Name) name.Text = changed.Name;
        Changed();
        return true;
    }

    /// <summary>Asks what to do with unsaved changes. False means stay where we are.</summary>
    bool FinishEditing()
    {
        if (!HasChanges) return true;
        if (!SettingsStore.Now.AskSaveSiteChanges) return Apply();
        switch (MessageBox.Show(this, $"Save the changes to {shown!.Name}?", "Site Manager", MessageBoxButtons.YesNoCancel))
        {
            case DialogResult.Yes: return Apply();
            case DialogResult.No: ShowSelected(); return true;
            default: return false;
        }
    }

    bool Save()
    {
        try { store.Save(); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"The site list could not be saved.\n\n{e.Message}", "Site Manager");
            return false;
        }
    }
}
