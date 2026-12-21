namespace ProTransfer;

/// <summary>The program's Settings window: a list of pages on the left, the chosen page on the right.</summary>
sealed class SettingsWindow : Form
{
    readonly Func<int, int> S;
    readonly ListBox pages = new() { IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
    readonly Panel holder = new();
    readonly List<(string Name, Panel Page)> all = [];

    // Transfers
    readonly NumericUpDown retryUploads = Number(0, 99), retryDownloads = Number(0, 99), stallSeconds = Number(5, 3600);
    readonly CheckBox restartStalled = new() { Text = "Start a transfer again when no data has moved for", AutoSize = true };

    // Confirmations
    readonly CheckBox askDelete = Tick("Deleting files and folders"), askClear = Tick("Clearing the queue"),
        askClose = Tick("Closing ProTransfer while files are being sent"), askDeleteSite = Tick("Deleting a site in Site Manager"),
        askSave = Tick("Leaving a site in Site Manager with unsaved changes");

    // Folders
    readonly RadioButton startDesktop = new() { Text = "The Desktop", AutoSize = true }, startLast = new() { Text = "The folder it was last in", AutoSize = true },
        startChosen = new() { Text = "This folder:", AutoSize = true };
    readonly TextBox chosenFolder = new();
    readonly Button browse = new() { Text = "Browse..." };
    readonly CheckBox checkSpace = Tick("Check there is enough free space before each download");

    // Log
    readonly CheckBox saveLog = Tick("Save the log to a file, one file a day, kept for 30 days");

    public AppSettings Result { get; private set; }

    public SettingsWindow(Func<int, int> scale, AppSettings now)
    {
        S = scale;
        Result = now;
        Text = "Settings";
        Font = new Font("Segoe UI", 9);
        Icon = Pictures.Window();
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(S(620), S(400));

        pages.Bounds = new Rectangle(S(10), S(10), S(150), S(340));
        holder.Bounds = new Rectangle(S(172), S(10), S(438), S(340));
        var accept = new Button { Text = "OK", Bounds = new Rectangle(S(430), S(362), S(85), S(27)), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(S(525), S(362), S(85), S(27)), DialogResult = DialogResult.Cancel };
        Controls.AddRange([pages, holder, accept, cancel]);
        AcceptButton = accept;
        CancelButton = cancel;

        AddPage("Transfers", TransfersPage(now));
        AddPage("Confirmations", ConfirmationsPage(now));
        AddPage("Folders", FoldersPage(now));
        AddPage("Log", LogPage(now));

        pages.SelectedIndexChanged += (_, _) => Show(pages.SelectedIndex);
        pages.SelectedIndex = 0;
        accept.Click += (_, _) => Result = Read(now);
    }

    void AddPage(string name, Panel page)
    {
        page.Dock = DockStyle.Fill;
        page.Visible = false;
        holder.Controls.Add(page);
        all.Add((name, page));
        pages.Items.Add(name);
    }

    void Show(int index)
    {
        for (var i = 0; i < all.Count; i++) all[i].Page.Visible = i == index;
    }

    Panel TransfersPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "When a file fails", ref y);
        Row(page, "Try a failed upload again", retryUploads, "more times", ref y);
        Row(page, "Try a failed download again", retryDownloads, "more times", ref y);
        y += S(12);
        Heading(page, "When a transfer gets stuck", ref y);
        restartStalled.Location = new Point(S(4), y + S(3));
        stallSeconds.Bounds = new Rectangle(restartStalled.Left + S(300), y, S(60), S(23));
        page.Controls.AddRange([restartStalled, stallSeconds, new Label { Text = "seconds", AutoSize = true, Location = new Point(stallSeconds.Right + S(6), y + S(3)) }]);
        restartStalled.CheckedChanged += (_, _) => stallSeconds.Enabled = restartStalled.Checked;

        retryUploads.Value = Math.Clamp(now.RetryUploads, 0, 99);
        retryDownloads.Value = Math.Clamp(now.RetryDownloads, 0, 99);
        restartStalled.Checked = now.StallSeconds > 0;
        stallSeconds.Value = now.StallSeconds > 0 ? Math.Clamp(now.StallSeconds, 5, 3600) : 60;
        stallSeconds.Enabled = restartStalled.Checked;
        return page;
    }

    Panel FoldersPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Your PC side opens in", ref y);
        foreach (var radio in new[] { startDesktop, startLast, startChosen })
        {
            radio.Location = new Point(S(4), y);
            page.Controls.Add(radio);
            y += S(28);
        }
        chosenFolder.Bounds = new Rectangle(S(24), y, S(320), S(23));
        browse.Bounds = new Rectangle(chosenFolder.Right + S(6), y - S(1), S(82), S(25));
        page.Controls.AddRange([chosenFolder, browse]);
        y += S(40);
        Heading(page, "Downloads", ref y);
        checkSpace.Location = new Point(S(4), y);
        page.Controls.Add(checkSpace);

        (now.StartIn switch { StartFolder.LastUsed => startLast, StartFolder.Chosen => startChosen, _ => startDesktop }).Checked = true;
        chosenFolder.Text = now.ChosenFolder;
        checkSpace.Checked = now.CheckFreeSpace;
        void Enable() => chosenFolder.Enabled = browse.Enabled = startChosen.Checked;
        startChosen.CheckedChanged += (_, _) => Enable();
        Enable();
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { SelectedPath = Directory.Exists(chosenFolder.Text) ? chosenFolder.Text : "", UseDescriptionForTitle = true, Description = "Your PC side opens in" };
            if (picker.ShowDialog(this) == DialogResult.OK) chosenFolder.Text = picker.SelectedPath;
        };
        return page;
    }

    Panel LogPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Log", ref y);
        saveLog.Location = new Point(S(4), y);
        saveLog.Checked = now.SaveLog;
        y += S(34);
        var open = new Button { Text = "Open the Log Folder", Bounds = new Rectangle(S(4), y, S(150), S(27)) };
        open.Click += (_, _) =>
        {
            Directory.CreateDirectory(LogFile.Folder);
            Shell.Open(LogFile.Folder);
        };
        page.Controls.AddRange([saveLog, open]);
        return page;
    }

    Panel ConfirmationsPage(AppSettings now)
    {
        var page = new Panel();
        var y = 0;
        Heading(page, "Ask first before", ref y);
        foreach (var (box, on) in new[] { (askDelete, now.AskDelete), (askClear, now.AskClearQueue), (askClose, now.AskCloseWhileTransferring), (askDeleteSite, now.AskDeleteSite), (askSave, now.AskSaveSiteChanges) })
        {
            box.Checked = on;
            box.Location = new Point(S(4), y);
            page.Controls.Add(box);
            y += S(28);
        }
        return page;
    }

    AppSettings Read(AppSettings now) => now with
    {
        AskDelete = askDelete.Checked,
        AskClearQueue = askClear.Checked,
        AskCloseWhileTransferring = askClose.Checked,
        AskDeleteSite = askDeleteSite.Checked,
        AskSaveSiteChanges = askSave.Checked,
        StartIn = startChosen.Checked && chosenFolder.Text.Trim().Length > 0 ? StartFolder.Chosen : startLast.Checked ? StartFolder.LastUsed : StartFolder.Desktop,
        ChosenFolder = chosenFolder.Text.Trim(),
        CheckFreeSpace = checkSpace.Checked,
        SaveLog = saveLog.Checked,
        RetryUploads = (int)retryUploads.Value,
        RetryDownloads = (int)retryDownloads.Value,
        StallSeconds = restartStalled.Checked ? (int)stallSeconds.Value : 0,
    };

    // ---- layout helpers ----

    void Heading(Panel page, string text, ref int y)
    {
        page.Controls.Add(new Label { Text = text, AutoSize = true, Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(0, 70, 140), Location = new Point(0, y) });
        y += S(26);
    }

    void Row(Panel page, string text, Control box, string after, ref int y)
    {
        page.Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(S(4), y + S(3)) });
        box.Bounds = new Rectangle(S(200), y, S(60), S(23));
        page.Controls.Add(box);
        page.Controls.Add(new Label { Text = after, AutoSize = true, Location = new Point(box.Right + S(6), y + S(3)) });
        y += S(30);
    }

    static CheckBox Tick(string text) => new() { Text = text, AutoSize = true };

    static NumericUpDown Number(int min, int max) => new() { Minimum = min, Maximum = max, TextAlign = HorizontalAlignment.Right };
}
