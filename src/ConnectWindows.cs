namespace ProTransfer;

/// <summary>Connects to a server that is not in the site list.</summary>
sealed class QuickConnect : Form
{
    readonly ComboBox connection = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly TextBox address = new(), user = new(), password = new() { UseSystemPasswordChar = true }, remotePath = new();
    readonly NumericUpDown port = new() { Minimum = 1, Maximum = 65535, Value = 21 };
    readonly Button connect;
    ConnectionType last;

    public Site? Chosen { get; private set; }

    public QuickConnect(Func<int, int> scale)
    {
        Text = "Quick Connect";
        Font = new Font("Segoe UI", 9);
        Icon = Pictures.Window();
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        ClientSize = new Size(scale(420), scale(230));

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

    void Accept()
    {
        var name = user.Text.Trim();
        Chosen = new Site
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
        DialogResult = DialogResult.OK;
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
            Heading = question.Changed ? "This server's certificate has changed" : "Do you trust this server?",
            Text = (question.Changed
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
