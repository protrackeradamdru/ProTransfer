namespace ProTransfer;

/// <summary>Connects to a server that is not in the site list.</summary>
sealed class QuickConnect : Form
{
    readonly ComboBox connection = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly TextBox address = new(), user = new(), password = new() { UseSystemPasswordChar = true }, remotePath = new();
    readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535, Value = 21 };
    readonly Button connect;
    readonly ComboBox history = new() { DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true };
    readonly Button addToSites = new(), forget = new();
    readonly SiteStore sites;
    ConnectionType last;
    /// <summary>The history entry the boxes were filled from, while they still match it.</summary>
    Site? picked;

    public Site? Chosen { get; private set; }

    public QuickConnect(Func<int, int> scale, SiteStore sites)
    {
        this.sites = sites;
        Text = "Quick Connect";
        Font = new Font("Segoe UI", 9);
        Icon = Pictures.Window();
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        ClientSize = new Size(scale(420), scale(268));

        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(scale(10)) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, scale(108)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        connection.Items.AddRange(SiteManager.ConnectionNames);
        connection.SelectedIndex = 0;
        connection.SelectedIndexChanged += (_, _) =>
        {
            var now = (ConnectionType)connection.SelectedIndex;
            if (port.Value == ProTransfer.Site.UsualPort(last)) port.Value = ProTransfer.Site.UsualPort(now);
            last = now;
        };
        // The history, with a button to put the chosen server in Site Manager and one to take it out of the history.
        var top = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true, Margin = Padding.Empty, Dock = DockStyle.Fill };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        history.Dock = DockStyle.Fill;
        history.DropDownWidth = scale(330);
        foreach (var (button, picture, tip) in new[] { (addToSites, Pictures.AddToSites(scale(20)), "Add to Site Manager"), (forget, Pictures.RemoveFromHistory(scale(20)), "Remove from history") })
        {
            button.Image = picture;
            button.Size = new Size(scale(28), scale(26));
            button.Margin = new Padding(scale(3), 0, 0, 0);
            button.AccessibleName = tip;
            new ToolTip().SetToolTip(button, tip);
        }
        top.Controls.AddRange([history, addToSites, forget]);
        history.Format += (_, e) => e.Value = e.ListItem is Site s ? Describe(s) : "";
        history.SelectedIndexChanged += (_, _) => { if (history.SelectedItem is Site s) Fill(s); UpdateHistoryButtons(); };
        addToSites.Click += (_, _) => AddToSites();
        forget.Click += (_, _) => Forget();
        Row("History:", top);
        FillHistory();

        Row("Address:", address);
        Row("Port:", port);
        Row("Connection type:", connection);
        Row("User name:", user);
        Row("Password:", password);
        Row("Remote path:", remotePath);

        connect = new Button { Text = "Connect", Size = new Size(scale(85), scale(27)), Enabled = false };
        var close = new Button { Text = "Close", Size = new Size(scale(85), scale(27)), DialogResult = DialogResult.Cancel };
        connect.Click += (_, _) => Accept();
        address.TextChanged += (_, _) => connect.Enabled = address.Text.Trim().Length > 0;
        foreach (var box in new Control[] { address, port, connection, user })
            box.TextChanged += (_, _) => { if (picked != null && !Matches(picked)) picked = null; UpdateHistoryButtons(); };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = scale(42), Padding = new Padding(scale(5), scale(4), scale(5), 0) };
        buttons.Controls.Add(close);
        buttons.Controls.Add(connect);
        Controls.Add(table);
        Controls.Add(buttons);
        AcceptButton = connect;
        CancelButton = close;

        void Row(string label, Control control)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight });
            control.Dock = control == port ? DockStyle.Left : DockStyle.Fill;
            control.AccessibleName = label.TrimEnd(':');
            table.Controls.Add(control);
        }
    }

    void FillHistory()
    {
        history.Items.Clear();
        foreach (var s in sites.History) history.Items.Add(s);
        history.Enabled = history.Items.Count > 0;
        UpdateHistoryButtons();
    }

    /// <summary>The address, with the port and user name too when the address alone would not tell entries apart.</summary>
    string Describe(Site s)
    {
        var same = sites.History.Count(h => h.Address == s.Address) > 1;
        var text = same ? $"{(s.UserName.Length > 0 ? s.UserName + "@" : "")}{s.Address}" : s.Address;
        if (s.Port != ProTransfer.Site.UsualPort(s.Connection) || same) text += $":{s.Port}";
        return same ? $"{text}  ({SiteManager.ConnectionNames[(int)s.Connection]})" : text;
    }

    void Fill(Site s)
    {
        var saved = sites.Find(s.Id) ?? s; // a server from Site Manager keeps its password there
        connection.SelectedIndex = (int)saved.Connection;
        address.Text = saved.Address;
        port.Value = Math.Clamp(saved.Port, 1, 65535);
        user.Text = saved.Login == LoginType.Anonymous ? "" : saved.UserName;
        password.Text = Secret.Decrypt(saved.EncryptedPassword) ?? "";
        remotePath.Text = saved.RemotePath;
        picked = saved;
        UpdateHistoryButtons();
    }

    bool Matches(Site s) => s.Address == address.Text.Trim() && s.Port == (int)port.Value && s.Connection == (ConnectionType)connection.SelectedIndex
        && (s.Login == LoginType.Anonymous ? "" : s.UserName) == user.Text.Trim();

    void UpdateHistoryButtons()
    {
        var chosen = history.SelectedItem as Site;
        forget.Enabled = chosen != null;
        addToSites.Enabled = address.Text.Trim().Length > 0 && (picked == null || sites.Find(picked.Id) == null); // not twice
    }

    void AddToSites()
    {
        var site = Built() with { Name = address.Text.Trim() };
        if (picked != null) site = site with { Id = picked.Id, TrustedCertificate = picked.TrustedCertificate, NeedsSessionReuse = picked.NeedsSessionReuse };
        sites.AddSite(site);
        picked = site;
        UpdateHistoryButtons();
    }

    void Forget()
    {
        if (history.SelectedItem is not Site s) return;
        sites.Forget(s.Id);
        FillHistory();
    }

    void Accept()
    {
        Chosen = Built();
        // Picked from the history and unchanged: the same server, so what was learned about it carries on.
        if (picked != null) Chosen = picked with { EncryptedPassword = Chosen.EncryptedPassword, RemotePath = Chosen.RemotePath };
        DialogResult = DialogResult.OK;
    }

    Site Built()
    {
        var name = user.Text.Trim();
        return new Site
        {
            Name = address.Text.Trim(),
            Address = address.Text.Trim(),
            Port = (int)port.Value,
            Connection = (ConnectionType)connection.SelectedIndex,
            Login = name.Length == 0 ? LoginType.Anonymous : LoginType.Normal,
            UserName = name,
            EncryptedPassword = Secret.Encrypt(password.Text),
            RemotePath = remotePath.Text.Trim(),
        };
    }
}

/// <summary>Asks whether to trust a certificate that Windows cannot vouch for.</summary>
static class CertificateWindow
{
    public static CertificateAnswer Ask(IWin32Window owner, CertificateQuestion question)
    {
        var always = new TaskDialogButton("Trust it and remember");
        var once = new TaskDialogButton("Trust it this time");
        var refuse = new TaskDialogButton("Do not connect");
        var page = new TaskDialogPage
        {
            Caption = "ProTransfer",
            Heading = question.Changed ? $"This server's {(question.HostKey ? "identity key" : "certificate")} has changed" : "Do you trust this server?",
            Text = question.HostKey
                ? (question.Changed
                    ? "It is not the one you trusted before. That is normal if the server was rebuilt. If not, do not connect."
                    : "ProTransfer has not met this server before. That is normal the first time you connect.")
                    + $"\n\nServer: {question.Address}\nKey type: {question.Owner}"
                : (question.Changed
                    ? "It is not the one you trusted before. That is normal if the server was rebuilt or its certificate was renewed. If not, do not connect."
                    : "Windows cannot confirm who runs it. That is normal for your own server.")
                    + $"\n\nServer: {question.Address}\nCertificate name: {question.Owner}\nGood until: {question.Expires:dd/MM/yyyy}",
            Expander = new TaskDialogExpander(string.Join(' ', question.Fingerprint.Chunk(4).Select(c => new string(c)))) { CollapsedButtonText = "Show fingerprint", ExpandedButtonText = "Hide fingerprint" },
            Buttons = { always, once, refuse },
            DefaultButton = question.Changed ? refuse : always,
            AllowCancel = true,
        };
        var answer = TaskDialog.ShowDialog(owner, page);
        return answer == always ? CertificateAnswer.TrustAlways : answer == once ? CertificateAnswer.TrustOnce : CertificateAnswer.Refuse;
    }
}
